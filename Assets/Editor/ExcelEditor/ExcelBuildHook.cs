using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

// 在 ArkFxBuildHook 生成 Android 文件清单之前安装快照。整个构建期间不重新生成 C#。
public sealed class ExcelBuildHook : IPreprocessBuildWithReport, IPostprocessBuildWithReport
{
    public int callbackOrder => -200;
    static string Work => Path.Combine(PathHelper.ExcelResPath, "Library", "ExcelBuild");
    static string Pending => Path.Combine(Work, "pending");
    static string AssetsRoot => Application.streamingAssetsPath;
    static readonly string[] Folders = { "Excel", "Data" };

    [InitializeOnLoadMethod]
    static void Initialize()
    {
        EditorApplication.delayCall += RecoverWhenIdle;
        EditorApplication.playModeStateChanged += state =>
        {
            if (state != PlayModeStateChange.ExitingEditMode ||
                File.Exists(Path.Combine(PathHelper.ConfigDataPath, "UnitData", "_index.txt"))) return;
            try { RefreshRuntime(ExcelHelper.FindWorkbooks(PathHelper.ExcelRoot)); }
            catch (Exception e)
            {
                EditorApplication.isPlaying = false;
                Debug.LogException(e);
            }
        };
    }

    // 失败的构建可能跳过 OnPostprocessBuild，域重载后也要恢复。
    static void RecoverWhenIdle()
    {
        if (!File.Exists(Pending)) return;
        if (BuildPipeline.isBuildingPlayer)
            EditorApplication.delayCall += RecoverWhenIdle;
        else Restore();
    }

    public static void RefreshRuntime(List<string> files)
    {
        string target = PathHelper.ConfigDataPath;
        string next = target + ".new-" + Guid.NewGuid().ToString("N");
        string previous = target + ".previous";
        try
        {
            Export(files, next);
            if (!Directory.Exists(target) && Directory.Exists(previous)) Directory.Move(previous, target);
            if (Directory.Exists(previous)) Directory.Delete(previous, true);
            if (Directory.Exists(target)) Directory.Move(target, previous);
            try { Directory.Move(next, target); }
            catch
            {
                if (Directory.Exists(previous)) Directory.Move(previous, target);
                throw;
            }
        }
        finally { if (Directory.Exists(next)) Directory.Delete(next, true); }
    }

    static void Export(List<string> files, string destination)
    {
        ExcelHelper.ExportSnapshot(files, destination);
        foreach (string path in Directory.EnumerateFiles(destination, "*.txt", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) == "_index.txt") continue;
            int row = 0;
            foreach (string line in File.ReadLines(path))
            {
                row++;
                if (!string.IsNullOrWhiteSpace(line) && !StrictJsonValidator.TryValidateObject(line, out var error))
                    throw new InvalidDataException($"{path} 第 {row} 行 JSON 无效：{error}");
            }
        }
        foreach (string table in new[] { "CardData", "UnitData", "SkillData", "BuffData",
                     "BulletData", "ModifyData", "EffectData", "ContractData", "SpineData" })
        {
            string index = Path.Combine(destination, table, "_index.txt");
            if (!File.Exists(index) || !File.ReadLines(index).Any(line => !string.IsNullOrWhiteSpace(line) && (table != "UnitData" || line != "0")))
                throw new InvalidDataException("缺少必要配置表：" + table);
        }
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        Restore();
        try
        {
            Prepare();
            EditorApplication.delayCall += RecoverWhenIdle;
            AssetDatabase.Refresh();
        }
        catch (Exception e)
        {
            Restore();
            throw new BuildFailedException("Excel 构建失败：" + e);
        }
    }

    internal static void Prepare()
    {
        Directory.CreateDirectory(Work);
        string stage = Path.Combine(Work, "stage");
        if (File.Exists(Pending)) throw new IOException("上一次 Excel 构建尚未恢复");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        string excel = Path.Combine(stage, "Excel");
        string source = PathHelper.ExcelRoot;
        Directory.CreateDirectory(excel);
        foreach (var path in ExcelHelper.FindWorkbooks(source))
        {
            string output = Path.Combine(excel, path.Substring(source.Length + 1));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.Copy(path, output);
        }
        // 原有随表分发的攻击范围编辑器及其配置。
        foreach (string name in new[] { "攻击范围编辑器.exe", "data.sav" })
            if (File.Exists(Path.Combine(source, name)))
                File.Copy(Path.Combine(source, name), Path.Combine(excel, name));

        // 从已复制的同一批字节导出，避免构建中源文件被修改导致 Excel 和 Data 不一致。
        var files = ExcelHelper.FindWorkbooks(excel);
        Export(files, Path.Combine(stage, "Data"));
        ExcelExportEditor.CheckGeneratedClasses(files);
        Directory.CreateDirectory(AssetsRoot);
        Directory.CreateDirectory(Path.Combine(Work, "original"));
        File.WriteAllText(Pending, "ExcelBuild");
        foreach (string name in Folders)
        {
            string live = Path.Combine(AssetsRoot, name);
            if (Directory.Exists(live)) Directory.Move(live, Path.Combine(Work, "original", name));
            Directory.Move(Path.Combine(stage, name), live);
        }
    }

    public void OnPostprocessBuild(BuildReport report) => Restore();

    internal static void Restore()
    {
        if (!File.Exists(Pending)) return;
        foreach (string name in Folders)
        {
            string live = Path.Combine(AssetsRoot, name);
            string stage = Path.Combine(Work, "stage", name);
            string original = Path.Combine(Work, "original", name);
            // stage 缺失表示该快照已安装。每次移动后均可中断并重复恢复。
            if (!Directory.Exists(stage) && Directory.Exists(live)) Directory.Move(live, stage);
            if (Directory.Exists(original)) Directory.Move(original, live);
        }
        File.Delete(Pending);
        ArkFxBuildHook.RegenerateFileList();
        AssetDatabase.Refresh();
    }
}
