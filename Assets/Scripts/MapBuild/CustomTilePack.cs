// 可单独复制到其他 Unity 工程的 Assets/Editor。无需 zhou-master 或 Addressables。
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using System.IO.Compression;
#endif

[Serializable]
public sealed class CustomTilePack
{
    public int version;
    public string packId, platform, unity, sha256;
    public string[] ids;
    /// <summary>可选：与 ids 一一对应的显示名（笔刷列表显示用，如「黑流树海·花海·低地001」）。老包没有这个字段。</summary>
    public string[] displayNames;
    public const string RootName = "CustomizationModel";
    public const string Manifest = "pack.json";
    public string FileName => "tiles_" + packId + ".bundle";

    public static bool ValidId(string value) => value != null && Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9_-]{0,47}\z");

    public static bool ValidPackId(string value) => ValidId(value) && value != "android";

    public static string Digest(string file)
    {
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
    }

    public static void Validate(GameObject model)
    {
        if (!model || !model.activeSelf || model.GetComponentsInChildren<Component>(true).Any(c =>
            !(c is Transform) && !(c is MeshFilter) && !(c is MeshRenderer)))
            throw new InvalidDataException("仅支持启用的静态模型，移除脚本、碰撞体及其他组件");
        var renderers = model.GetComponentsInChildren<MeshRenderer>(true);
        if (renderers.Length == 0 || renderers.Length > 128 || !renderers.Any(r => r.enabled))
            throw new InvalidDataException("模型需要 1～128 个 MeshRenderer");
        long indices = 0;
        foreach (var r in renderers)
        {
            var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
            var materials = r.sharedMaterials;
            if (!mesh || mesh.vertexCount == 0 || materials.Length != mesh.subMeshCount ||
                materials.Any(m => !m || !m.shader || m.shader.name == "Hidden/InternalErrorShader"))
                throw new InvalidDataException("网格或材质槽缺失 " + r.name);
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                if (mesh.GetTopology(i) != MeshTopology.Triangles) throw new InvalidDataException("只支持三角网格");
                indices += mesh.GetIndexCount(i);
            }
        }
        if (indices < 3 || indices > 300000) throw new InvalidDataException("每款皮肤需包含 1～100000 个三角形");
    }

#if UNITY_EDITOR
    [MenuItem("Tools/地图换皮/导出自定义皮肤包（选中文件夹）")]
    public static void ExportSelection()
    {
        string path = AssetDatabase.GetAssetPath(Selection.activeObject);
        if (!AssetDatabase.IsValidFolder(path)) throw new InvalidDataException("请在 Project 选中一个皮肤包文件夹");
        Debug.Log("[CustomTilePack] " + Export(path));
    }

    /// <param name="zipStem">zip 主名（不含 .zip）。传 null 时退回旧的 `<packId>-<平台>-<sha12>`。</param>
    public static string Export(string folder, string[] displayNames = null, string zipStem = null)
    {
        var target = EditorUserBuildSettings.activeBuildTarget;
        if (target != BuildTarget.StandaloneWindows64 && target != BuildTarget.Android)
            throw new NotSupportedException("请切换至 Windows x64 或 Android");
        var pack = new CustomTilePack { version = 1, packId = Path.GetFileName(folder), unity = Application.unityVersion,
            platform = target.ToString() };
        var models = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly)
            .Where(f => Regex.IsMatch(f, @"\.(prefab|fbx|obj)$", RegexOptions.IgnoreCase))
            .Select(f => f.Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        pack.ids = models.Select(Path.GetFileNameWithoutExtension).ToArray();
        if (displayNames != null && displayNames.Length == pack.ids.Length)
            pack.displayNames = displayNames;
        if (!ValidPackId(pack.packId) || pack.ids.Length < 1 || pack.ids.Length > 128 ||
            pack.ids.Any(id => !ValidId(id)) || pack.ids.Distinct().Count() != pack.ids.Length)
            throw new InvalidDataException("包目录和模型名使用 1～48 位小写英文、数字、下划线或短横线，以字母或数字开头，根目录放 1～128 个不同名的模型");
        foreach (string model in models)
        {
            try { Validate(AssetDatabase.LoadAssetAtPath<GameObject>(model)); }
            catch (Exception e) { throw new InvalidDataException(model + "  " + e.Message, e); }
        }
        string stage = Path.GetFullPath($"Library/CustomTiles/{target}/{pack.packId}");
        Directory.CreateDirectory(stage);
        var build = new AssetBundleBuild { assetBundleName = pack.FileName, assetNames = models, addressableNames = pack.ids };
        var result = BuildPipeline.BuildAssetBundles(stage, new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode |
            BuildAssetBundleOptions.ForceRebuildAssetBundle, target);
        if (!result || result.GetAllDependencies(pack.FileName).Length != 0)
            throw new InvalidDataException("构建失败或依赖其他包");
        if (target == BuildTarget.StandaloneWindows64 && Application.platform == RuntimePlatform.WindowsEditor)
        {
            var check = AssetBundle.LoadFromFile(Path.Combine(stage, pack.FileName));
            if (!check) throw new InvalidDataException("请确认已启用 Unity 的 Asset Bundle 模块");
            try
            {
                if (!check.GetAllAssetNames().OrderBy(id => id, StringComparer.Ordinal)
                    .SequenceEqual(pack.ids.OrderBy(id => id, StringComparer.Ordinal)))
                    throw new InvalidDataException("包内模型与导出清单不一致");
            }
            finally { check.Unload(true); }
        }
        pack.sha256 = Digest(Path.Combine(stage, pack.FileName));
        File.WriteAllText(Path.Combine(stage, Manifest), JsonUtility.ToJson(pack, true));
        var output = Path.GetFullPath("Release/CustomTiles/" + target);
        Directory.CreateDirectory(output);
        string stem = string.IsNullOrEmpty(zipStem)
            ? $"{pack.packId}-{target}-{pack.sha256.Substring(0, 12)}"
            : zipStem;
        string zip = Path.Combine(output, stem + ".zip");
        using (var stream = File.Create(zip + ".tmp"))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (string file in new[] { Manifest, pack.FileName })
            {
                using (var input = File.OpenRead(Path.Combine(stage, file)))
                using (var dest = archive.CreateEntry(pack.packId + "/" + file).Open()) input.CopyTo(dest);
            }
        }
        if (File.Exists(zip)) File.Replace(zip + ".tmp", zip, null);
        else File.Move(zip + ".tmp", zip);
        return zip;
    }
#endif
}
