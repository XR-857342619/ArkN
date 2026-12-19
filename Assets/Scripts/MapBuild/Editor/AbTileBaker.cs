// 把 Tools/AbTileConvert 的输出（bake.json + textures/*.png）烘成 Unity 资产，并导出成
// CustomTilePack 皮肤包。只在编辑器用；不依赖 Newtonsoft，JsonUtility 直接读。
//
// 批处理：-executeMethod AbTileBaker.Build -abTileDir <目录> -packId <包 ID>
// 编辑器：Tools → 地图换皮 → 从 AbTileConvert 目录导出自定义皮肤包
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class AbTileBaker
{
    [Serializable]
    class Job
    {
        public string packId;
        // zip 命名用：活动名/章节名 + 英文主题键 + 分包序号（单包时 part=parts=1，名字里不写序号）
        public string groupName, theme;
        public int part, parts;
        public Art[] art;
        public Model[] models;
    }
    [Serializable]
    class Art
    {
        public string name;
        public float[] color, emissionColor, mainTexScale, mainTexOffset;
        public float metallic, smoothness, cutoff, mode, bumpScale, occlusionStrength;
        public string mainTex, bumpTex, metalTex, emissionTex, occlusionTex;
        public bool cutout, emission, normalmap, metallicgloss;
    }
    [Serializable]
    class Model { public string id, kind, name, displayName; public float[] positions, normals, uv; public Slot[] slots; }
    [Serializable]
    class Slot { public string material; public int[] triangles; }

    const string Root = "Assets/AbTilePacks";
    // Play 模式验证用：编辑器里 Application.streamingAssetsPath 就是 Assets/StreamingAssets
    public const string StreamingCustom = "Assets/StreamingAssets/" + CustomTilePack.RootName;

    // ---------- 贴图 ----------
    static bool IsNormalName(string file) =>
        file.IndexOf("BumpMap", StringComparison.OrdinalIgnoreCase) >= 0;

    static bool IsLinearName(string file) =>
        file.IndexOf("MetallicGlossMap", StringComparison.OrdinalIgnoreCase) >= 0 ||
        file.IndexOf("OcclusionMap", StringComparison.OrdinalIgnoreCase) >= 0;

    static void ImportTexture(string target, string source, bool normal, bool linear)
    {
        File.Copy(source, target, true);
        AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport);
        var importer = AssetImporter.GetAtPath(target) as TextureImporter;
        if (!importer) throw new InvalidDataException("无法读取贴图导入设置 " + target);
        importer.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        importer.sRGBTexture = !linear;
        importer.mipmapEnabled = true;
        importer.maxTextureSize = 2048;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.SaveAndReimport();
    }

    // ---------- 材质 ----------
    static void SetupBlend(Material mat, int mode)
    {
        switch (mode)
        {
            case 1:   // Cutout
                mat.SetFloat("_Mode", 1);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.renderQueue = 2450;
                break;
            case 2:   // Fade
                mat.SetFloat("_Mode", 2);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.renderQueue = 3000;
                break;
            case 3:   // Transparent
                mat.SetFloat("_Mode", 3);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = 3000;
                break;
            default:  // Opaque
                mat.SetFloat("_Mode", 0);
                mat.SetOverrideTag("RenderType", "");
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = -1;
                break;
        }
    }

    static Material MakeMaterial(Art art, string folder, Dictionary<string, Texture2D> textures)
    {
        var shader = Shader.Find("Standard");
        if (!shader) throw new InvalidDataException("找不到 Standard 着色器");
        var mat = new Material(shader) { name = art.name };

        Texture2D Tex(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            if (textures.TryGetValue(file, out var t)) return t;
            throw new InvalidDataException(art.name + ": 贴图缺失 " + file);
        }

        if (art.color != null && art.color.Length >= 4)
            mat.SetColor("_Color", new Color(art.color[0], art.color[1], art.color[2], art.color[3]));
        var main = Tex(art.mainTex);
        if (main)
        {
            mat.mainTexture = main;
            var s = art.mainTexScale != null && art.mainTexScale.Length >= 2 ? art.mainTexScale : new[] { 1f, 1f };
            var o = art.mainTexOffset != null && art.mainTexOffset.Length >= 2 ? art.mainTexOffset : new[] { 0f, 0f };
            mat.mainTextureScale = new Vector2(s[0], s[1]);
            mat.mainTextureOffset = new Vector2(o[0], o[1]);
        }
        mat.SetFloat("_Glossiness", art.smoothness);
        mat.SetFloat("_Metallic", art.metallic);
        mat.SetFloat("_Cutoff", art.cutoff);
        mat.SetFloat("_BumpScale", art.bumpScale <= 0 ? 1f : art.bumpScale);
        mat.SetFloat("_OcclusionStrength", art.occlusionStrength <= 0 ? 1f : art.occlusionStrength);

        if (art.normalmap && !string.IsNullOrEmpty(art.bumpTex))
        {
            mat.SetTexture("_BumpMap", Tex(art.bumpTex));
            mat.EnableKeyword("_NORMALMAP");
        }
        if (art.metallicgloss && !string.IsNullOrEmpty(art.metalTex))
        {
            mat.SetTexture("_MetallicGlossMap", Tex(art.metalTex));
            mat.EnableKeyword("_METALLICGLOSSMAP");
        }
        if (art.emission)
        {
            mat.EnableKeyword("_EMISSION");
            if (!string.IsNullOrEmpty(art.emissionTex)) mat.SetTexture("_EmissionMap", Tex(art.emissionTex));
            if (art.emissionColor != null && art.emissionColor.Length >= 4)
                mat.SetColor("_EmissionColor", new Color(art.emissionColor[0], art.emissionColor[1],
                                                         art.emissionColor[2], art.emissionColor[3]));
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }
        if (!string.IsNullOrEmpty(art.occlusionTex)) mat.SetTexture("_OcclusionMap", Tex(art.occlusionTex));
        SetupBlend(mat, Mathf.RoundToInt(art.mode));

        string path = folder + "/Materials/" + art.name + ".mat";
        AssetDatabase.CreateAsset(mat, path);
        return mat;
    }

    // ---------- 网格 ----------
    static Vector3[] Vectors(float[] f)
    {
        if (f == null || f.Length % 3 != 0) throw new InvalidDataException("顶点数组长度不是 3 的倍数");
        var v = new Vector3[f.Length / 3];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        return v;
    }

    static Mesh MakeMesh(Model model)
    {
        var mesh = new Mesh { name = model.id };
        mesh.SetVertices(Vectors(model.positions));
        mesh.SetNormals(Vectors(model.normals));
        if (model.uv == null || model.uv.Length != mesh.vertexCount * 2)
            throw new InvalidDataException(model.id + ": UV 数量与顶点不符");
        var uvs = new Vector2[mesh.vertexCount];
        for (int i = 0; i < uvs.Length; i++) uvs[i] = new Vector2(model.uv[i * 2], model.uv[i * 2 + 1]);
        mesh.SetUVs(0, uvs);
        if (model.slots == null || model.slots.Length == 0)
            throw new InvalidDataException(model.id + ": 没有材质槽");
        mesh.subMeshCount = model.slots.Length;
        for (int i = 0; i < model.slots.Length; i++)
        {
            var triangles = model.slots[i].triangles;
            if (triangles == null || triangles.Length == 0 || triangles.Length % 3 != 0)
                throw new InvalidDataException(model.id + ": 槽位三角索引异常");
            if (triangles.Any(t => t < 0 || t >= mesh.vertexCount))
                throw new InvalidDataException(model.id + ": 三角索引越界");
            mesh.SetTriangles(triangles, i);
        }
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return mesh;
    }

    // ---------- 入口 ----------
    public static string BuildFrom(string sourceDir, string packId = null)
    {
        string bakeFile = Path.Combine(sourceDir, "bake.json");
        if (!File.Exists(bakeFile))
            throw new InvalidDataException("目录里没有 bake.json，先用 Tools/AbTileConvert 导出：" + sourceDir);
        var job = JsonUtility.FromJson<Job>(File.ReadAllText(bakeFile));
        if (job == null || job.models == null || job.models.Length == 0)
            throw new InvalidDataException("bake.json 为空或没有模型");
        if (!CustomTilePack.ValidId(job.packId) || (packId != null && job.packId != packId))
            throw new InvalidDataException("包 ID 无效或与 bake.json 不一致: " + job.packId);
        packId = job.packId;
        if (job.models.Select(m => m.id).Distinct().Count() != job.models.Length)
            throw new InvalidDataException("模型 ID 重复");
        if (job.models.Any(m => !CustomTilePack.ValidId(m.id)))
            throw new InvalidDataException("模型 ID 不合法（需 1~48 位小写字母/数字/下划线/短横线）");

        string folder = Root + "/" + packId;
        if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        Directory.CreateDirectory(folder + "/Textures");
        Directory.CreateDirectory(folder + "/Materials");
        Directory.CreateDirectory(folder + "/Meshes");

        // 1) 贴图
        var textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        var srcTex = Path.Combine(sourceDir, "textures");
        foreach (var file in Directory.GetFiles(srcTex, "*.png").Select(Path.GetFileName).OrderBy(f => f))
        {
            string target = folder + "/Textures/" + file;
            ImportTexture(target, Path.Combine(srcTex, file), IsNormalName(file), IsLinearName(file));
            textures[file] = AssetDatabase.LoadAssetAtPath<Texture2D>(target);
        }

        // 2) 材质
        var materials = new Dictionary<string, Material>();
        foreach (var art in job.art) materials[art.name] = MakeMaterial(art, folder, textures);

        // 3) 网格 + Prefab（Prefab 必须放在包目录第一层，Export 按它取模型列表）
        foreach (var model in job.models)
        {
            var mesh = MakeMesh(model);
            AssetDatabase.CreateAsset(mesh, folder + "/Meshes/" + model.id + ".asset");
            var go = new GameObject(model.id);
            try
            {
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = model.slots.Select(s =>
                {
                    if (materials.TryGetValue(s.material, out var m)) return m;
                    throw new InvalidDataException(model.id + ": 缺材质 " + s.material);
                }).ToArray();
                if (!PrefabUtility.SaveAsPrefabAsset(go, folder + "/" + model.id + ".prefab"))
                    throw new InvalidDataException("Prefab 保存失败 " + model.id);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        int prefabs = Directory.GetFiles(folder, "*.prefab").Length;
        if (prefabs != job.models.Length)
            throw new InvalidDataException("Prefab 数量不符: " + prefabs + " != " + job.models.Length);

        // 笔刷显示名：与 Export 的 ids 顺序一致（按 prefab 文件名 = 模型 id 排序）
        var displayNames = job.models.OrderBy(m => m.id, StringComparer.Ordinal)
            .Select(m => string.IsNullOrEmpty(m.displayName) ? "" : m.displayName).ToArray();
        return CustomTilePack.Export(folder, displayNames, ZipStem(job));
    }

    /// <summary>
    /// zip 主名：`<活动名/章节名>-<主题名>[-NNN]-<平台>`，与 Tools/AbTileConvert/bake.py 的 zip_stem 一致。
    /// 主题名直接用英文主题键；缺活动名或主题名（装置包等）退回 `<packId>-<平台>`；
    /// 只有超过 128 上限被拆包（parts > 1）才追加 -001/-002。
    /// </summary>
    static string ZipStem(Job job)
    {
        string tag = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android ? "android" : "win";
        string group = CleanName(job.groupName), theme = CleanName(job.theme);
        if (string.IsNullOrEmpty(group) || string.IsNullOrEmpty(theme))
            return job.packId + "-" + tag;
        string stem = group + "-" + theme;
        if (job.parts > 1) stem += "-" + job.part.ToString("000");
        return stem + "-" + tag;
    }

    static string CleanName(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder();
        foreach (char c in text)
            builder.Append(c < 32 || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
        return builder.ToString().Trim().Trim('.').Trim();
    }

    static string[] CommandArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1].Split(';') : null;
    }

    [MenuItem("Tools/地图换皮/从 AbTileConvert 目录导出自定义皮肤包")]
    public static void ExportFromMenu()
    {
        string dir = EditorUtility.OpenFolderPanel("选择 AbTileConvert 输出目录（含 bake.json）", "", "");
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            string zip = BuildFrom(dir);
            EditorUtility.RevealInFinder(zip);
            Debug.Log("[AbTileBaker] " + zip);
            if (EditorUtility.DisplayDialog("导出完成",
                "是否同时安装到 StreamingAssets/CustomizationModel，方便 Play 模式直接验证？",
                "安装到 StreamingAssets", "不用"))
            {
                string installed = InstallToStreamingAssets(zip);
                EditorUtility.RevealInFinder(installed);
                Debug.Log("[AbTileBaker] 已安装到 " + installed + "；进入 Play 模式后在皮肤笔刷的「自定义」里可见");
            }
        }
        catch (Exception e)
        {
            EditorUtility.DisplayDialog("导出失败", e.Message, "好");
            throw;
        }
    }

    // 只允许标准的两文件 ZIP，先在 Library 核验，再整体移入唯一安装根。
    public static string InstallToStreamingAssets(string zip)
    {
        if (BuildPipeline.isBuildingPlayer || File.Exists("Library/TileSkinBuildSwap/pending.json"))
            throw new InvalidOperationException("正在隔离构建资源，请先恢复工程目录");
        using var archive = ZipFile.OpenRead(zip);
        var files = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToArray();
        var manifest = files.SingleOrDefault(e => e.Name == CustomTilePack.Manifest);
        if (files.Length != 2 || manifest == null || manifest.Length > 65536)
            throw new InvalidDataException("需要一个 pack.json 和一个 bundle");
        string text;
        using (var reader = new StreamReader(manifest.Open())) text = reader.ReadToEnd();
        var pack = JsonUtility.FromJson<CustomTilePack>(text);
        if (pack == null || !CustomTilePack.ValidPackId(pack.packId) ||
            manifest.FullName != pack.packId + "/" + CustomTilePack.Manifest ||
            pack.version != 1 || pack.unity != Application.unityVersion ||
            (pack.platform != "StandaloneWindows64" && pack.platform != "Android") ||
            pack.ids == null || pack.ids.Length < 1 || pack.ids.Length > 128 ||
            pack.ids.Any(id => !CustomTilePack.ValidId(id)) || pack.ids.Distinct().Count() != pack.ids.Length)
            throw new InvalidDataException("清单、目录、平台或模型 ID 无效");
        var bundle = files.SingleOrDefault(e => e.FullName == pack.packId + "/" + pack.FileName);
        if (bundle == null || bundle.Length == 0) throw new InvalidDataException("缺少对应的 bundle");

        string parent = pack.platform == "Android" ? StreamingCustom + "/Android" : StreamingCustom;
        string target = parent + "/" + pack.packId;
        Directory.CreateDirectory(StreamingCustom);
        if ((File.GetAttributes(StreamingCustom) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("安装根目录不能是链接");
        Directory.CreateDirectory(parent);
        if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("平台目录不能是链接");
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("已有同名目录，请先备份或通过工作台更新：" + target);

        var stage = Path.Combine("Library", "SkinInstall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string jsonFile = Path.Combine(stage, CustomTilePack.Manifest);
        string bundleFile = Path.Combine(stage, pack.FileName);
        try
        {
            manifest.ExtractToFile(jsonFile);
            bundle.ExtractToFile(bundleFile);
            if (CustomTilePack.Digest(bundleFile) != pack.sha256) throw new InvalidDataException("SHA-256 不匹配");
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                File.Delete(jsonFile);
                File.Delete(bundleFile);
                Directory.Delete(stage);
            }
        }
        AssetDatabase.Refresh();
        return target;
    }

    [MenuItem("Tools/地图换皮/安装皮肤包 ZIP 到 StreamingAssets（Play 模式验证）")]
    public static void InstallFromMenu()
    {
        string zip = EditorUtility.OpenFilePanel("选择皮肤包 zip",
            "Release/CustomTiles/" + EditorUserBuildSettings.activeBuildTarget, "zip");
        if (string.IsNullOrEmpty(zip)) return;
        string installed = InstallToStreamingAssets(zip);
        EditorUtility.RevealInFinder(installed);
        Debug.Log("[AbTileBaker] 已安装到 " + installed + "；进入 Play 模式后在皮肤笔刷的「自定义」里可见");
    }

    [Serializable]
    class Batch { public string platform, root; public string[] ids; }

    // 每个平台独立启动一次 Unity，读取同一批已经分片并分配好 ID 的输入。
    public static void BuildBatch()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("仅限批处理");
        var args = CommandArg("-abTileBatch");
        if (args == null || args.Length != 1) throw new InvalidDataException("缺少批次文件");
        var batch = JsonUtility.FromJson<Batch>(File.ReadAllText(args[0]));
        if (batch == null || batch.platform != EditorUserBuildSettings.activeBuildTarget.ToString() ||
            batch.ids == null || batch.ids.Length == 0 || batch.ids.Any(id => !CustomTilePack.ValidPackId(id)) ||
            batch.ids.Distinct().Count() != batch.ids.Length)
            throw new InvalidDataException("目标平台或批次 ID 错误");
        var outputs = batch.ids.Select(id => BuildFrom(Path.Combine(batch.root, id), id)).ToArray();
        File.WriteAllLines("output.txt", outputs);
    }

    // 批处理：-executeMethod AbTileBaker.Build -abTileDir <目录> -packId <包 ID> [-installStreaming 1]
    public static void Build()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("仅限批处理；编辑器内请用菜单");
        var dirs = CommandArg("-abTileDir");
        var ids = CommandArg("-packId");
        if (dirs == null || dirs.Length != 1 || ids == null || ids.Length != 1)
            throw new InvalidDataException("用法: -abTileDir <目录> -packId <包 ID>");
        string zip = BuildFrom(dirs[0], ids[0]);
        File.WriteAllText("output.txt", zip);
        Debug.Log("[AbTileBaker] " + zip);
        var install = CommandArg("-installStreaming");
        if (install != null && install.Length == 1 && install[0] == "1")
            File.WriteAllText("installed.txt", InstallToStreamingAssets(zip));
    }
}
