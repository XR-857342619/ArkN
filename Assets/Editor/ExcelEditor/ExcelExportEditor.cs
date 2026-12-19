using ExcelDataReader;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEditor;
using System.Linq;

public class ExcelExportEditor
{
    static string exportPath = "./Assets/Bundles/Data/";
    static string scriptPath = "./Assets/Scripts/Config/";


    /// <summary>
    /// 生成配置类时需要保留的字段初始值：表名.字段名 -> 初始值表达式。
    /// 菜单导表会重写 Assets/Scripts/Config/*.cs，
    /// 手工加在生成文件里的默认值会被覆盖，所以必须在这里维护。
    /// 目前只有 EffectData.LifeTime：表里不填时若为 0，Effect.Update 第一帧就会判定到期并回池。
    /// </summary>
    static readonly Dictionary<string, string> ExcelClassFieldInitializers = new Dictionary<string, string>()
    {
        { "EffectData.LifeTime", "5f" },
    };

    [MenuItem("Tools/导出配置")]
    public static void ExportAll()
    {
        var excelPaths = ExcelHelper.FindWorkbooks(PathHelper.ExcelRoot);
        if (excelPaths.Count == 0) throw new InvalidDataException("未找到可导出的 Excel");

        // 导出前先做全量基础校验：空 Id / 重复 Id / 跨表引用不存在 / 基础数值不合法。
        ExcelHelper.AppendExportLog("Tools/导出配置 开始");
        var errors = ExcelHelper.ValidateExcelFiles(excelPaths);
        if (errors.Count > 0)
        {
            string preview = string.Join("\n", errors.GetRange(0, Math.Min(12, errors.Count)));
            string more = errors.Count > 12 ? $"\n... 其余 {errors.Count - 12} 条见 Console" : "";
            Debug.LogError("[ExcelExportEditor] 配置校验失败：\n" + string.Join("\n", errors));
            ExcelHelper.AppendExportLog($"Tools/导出配置 中止：校验失败 {errors.Count} 条");
            string reportPath = WriteValidationReport(errors);
            if (!Application.isBatchMode)
            {
                EditorUtility.DisplayDialog("配置校验失败",
                    $"共 {errors.Count} 个问题，已阻止导出。\n\n{preview}{more}\n\n完整报告：{reportPath}", "确定");
            }
            return;
        }

        var classes = GenerateClasses(excelPaths);
        ExcelBuildHook.RefreshRuntime(excelPaths);
        foreach (var item in classes)
            File.WriteAllText(scriptPath + item.Key + ".cs", item.Value);
        ExportData(excelPaths);
        AssetDatabase.Refresh();
        ExcelHelper.AppendExportLog("Tools/导出配置 完成");
        Debug.Log("导出结束");
    }

    static string WriteValidationReport(List<string> errors)
    {
        try
        {
            string dir = PathHelper.ExportLogPath;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "ExcelValidationReport.txt");
            File.WriteAllLines(path, errors);
            return path;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ExcelExportEditor] 写入校验报告失败: " + e.Message);
            return "<写入失败>";
        }
    }

    public static void writeData(string fileName, string obj)
    {
        using (FileStream txt = new FileStream(exportPath + fileName, FileMode.Create))
        {
            using (StreamWriter sw = new StreamWriter(txt))
            {
                sw.Write(obj);
                sw.Close();
                txt.Close();
            }
        }
    }

    // 合并同名工作表的列，避免最后一个文件覆盖其它工作簿新增的字段。
    static Dictionary<string, string> GenerateClasses(List<string> files)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>();
        foreach (string file in files)
        using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = ExcelReaderFactory.CreateReader(stream))
        {
            do
            {
                string table = reader.Name;
                if (table.StartsWith("#")) continue;
                if (!tables.TryGetValue(table, out var fields))
                    tables.Add(table, fields = new Dictionary<string, string>());
                string[] ReadHeader()
                {
                    if (!reader.Read()) throw new InvalidDataException($"{file} / {table} 缺少表头");
                    return Enumerable.Range(0, reader.FieldCount)
                        .Select(i => reader.GetValue(i)?.ToString().Trim() ?? "").ToArray();
                }
                var notes = ReadHeader();
                var names = ReadHeader();
                var types = ReadHeader();
                for (int i = 0; i < names.Length; i++)
                {
                    string name = names[i];
                    if (notes[i].StartsWith("#") || name == "Id" || types[i] == "") continue;
                    if (name == "" || (fields.TryGetValue(name, out var old) && old != types[i]))
                        throw new InvalidDataException($"{file} / {table} 第 {i+1} 列字段名为空或类型冲突：{name}");
                    fields[name] = types[i];
                }
            } while (reader.NextResult());
        }

        var result = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            var code = new StringBuilder($"public class {table.Key} : IConfig \n{{\n");
            code.Append("      public string Id { get ; set ; }\n");
            foreach (var field in table.Value)
            {
                string type = field.Value;
                bool array = type.EndsWith("[]");
                string target = array ? type.Substring(0, type.Length - 2) : type;
                bool reference = tables.ContainsKey(target);
                string declared = reference ? (array ? "int[]" : "int?") : type;
                string initializer = ExcelClassFieldInitializers.TryGetValue(table.Key + "." + field.Key, out var init)
                    ? " = " + init : "";
                code.Append($"      public {declared} {field.Key}{initializer};\n");
                if (reference)
                {
                    string idType = array ? "string[]" : "string";
                    string suffix = array ? "Ids" : "Id";
                    code.Append($"      [ConfigRef(\"{target}\")] public {idType} {field.Key}{suffix};\n");
                }
            }
            result.Add(table.Key, code.Append("}\n").ToString());
        }
        return result;
    }

    internal static void CheckGeneratedClasses(List<string> files)
    {
        foreach (var item in GenerateClasses(files))
        {
            string path = scriptPath + item.Key + ".cs";
            if (!File.Exists(path) || File.ReadAllText(path).Replace("\r\n", "\n") != item.Value)
                throw new InvalidDataException($"{path} 与 Excel 不一致，请执行 Tools/导出配置 并等待编译完成。");
        }
    }

    // 内置回退文件使用同一次分类导出的结果，顺序与 _index.txt 相同。
    static void ExportData(List<string> files)
    {
        Directory.CreateDirectory(exportPath);
        foreach (string table in ExcelHelper.dic.Keys)
        {
            string directory = Path.Combine(PathHelper.ConfigDataPath, table);
            var lines = new List<string>();
            if (table == "UnitData") lines.AddRange(File.ReadLines(Path.Combine(directory, "0.txt")));
            foreach (string file in files)
            {
                string part = Path.Combine(directory, Path.GetFileNameWithoutExtension(file) + ".txt");
                if (File.Exists(part)) lines.AddRange(File.ReadLines(part).Where(line => !string.IsNullOrWhiteSpace(line)));
            }
            if (lines.Count != ExcelHelper.dic[table].Count)
                throw new InvalidDataException($"{table} 导出行数与索引不一致");
            File.WriteAllLines(Path.Combine(exportPath, table + ".txt"), lines);
        }
    }
}
