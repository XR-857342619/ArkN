using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>外部静态笔刷。只按包 ID 和模型 ID 查找，不占用工程的 GUID、短名或 Addressables 地址。</summary>
public static class CustomTileSkins
{
    public const string Prefix = "custom/";
    // 虚拟命名空间（不对应磁盘目录）：自定义包的 SkinAddress 与 SkinId 前缀。
    // 老地图存档里写的就是这个前缀，改名会让旧存档的自定义皮肤失联，故保持不动。
    public const string DirectoryKey = "Assets/Bundles/DungeonTile/Custom/";
    /// <summary>所有外置地块包的唯一来源。虚拟存档地址与安装路径相互独立。</summary>
    public static string Folder => Path.Combine(Application.streamingAssetsPath, CustomTilePack.RootName);

    sealed class Source
    {
        public TileSkinCatalog.Entry entry;
        public string file, key;
        public CustomTilePack pack;
        public GameObject template;
        public bool failed;
    }

    static readonly Dictionary<string, Source> sources = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, AssetBundle> bundles = new Dictionary<string, AssetBundle>();
    static readonly Dictionary<GameObject, TileSkinCatalog.Entry> templates = new Dictionary<GameObject, TileSkinCatalog.Entry>();
    static GameObject holder;

    public static IEnumerable<TileSkinCatalog.Entry> Entries => sources.Values.Where(s => !s.failed).Select(s => s.entry);
    public static TileSkinCatalog.Entry FromTemplate(GameObject model) =>
        model && templates.TryGetValue(model, out var e) ? e : null;

    static string Id(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        bool address = key.StartsWith(DirectoryKey, StringComparison.Ordinal);
        if (!address && !key.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        int start = address ? DirectoryKey.Length : Prefix.Length;
        int separator = key.IndexOf('/', start);
        if (separator <= start || separator == key.Length - 1 || key.IndexOf('/', separator + 1) >= 0)
            return null;
        return address ? Prefix + key.Substring(start) : key;
    }

    public static bool IsCustom(string key) => Id(key) != null;
    public static string Reference(SkinInfo info) => Id(info?.SkinId) ?? Id(info?.SkinAddress?.Replace('\\', '/'));
    public static TileSkinCatalog.Entry Find(string key) =>
        Id(key) is string id && sources.TryGetValue(id, out var src) && !src.failed ? src.entry : null;

#if UNITY_ANDROID && !UNITY_EDITOR
    // APK 内的 StreamingAssets 是 jar URI。只从本次构建的清单发现包，
    // 把需要 File API 的内容落到缓存，不枚举缓存目录，不接受用户另放的包。
    static readonly Dictionary<string, string> androidPackages = new Dictionary<string, string>();
    internal static string AndroidFolder(string name) =>
        androidPackages.TryGetValue(name, out var path) ? path : null;

    static async System.Threading.Tasks.Task<byte[]> ReadApk(string url)
    {
        using var request = UnityEngine.Networking.UnityWebRequest.Get(url);
        var op = request.SendWebRequest();
        while (!op.isDone) await System.Threading.Tasks.Task.Yield();
        if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
            throw new IOException(url + " " + request.error);
        return request.downloadHandler.data;
    }

    internal static async System.Threading.Tasks.Task PrepareAndroidAsync()
    {
        androidPackages.Clear();
        string[] files;
        try
        {
            var list = await ReadApk(Application.streamingAssetsPath + "/filelist.txt");
            files = System.Text.Encoding.UTF8.GetString(list).TrimStart('\uFEFF')
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[CustomTile] 无法读取 APK 资源清单 " + e.Message);
            return;
        }
        // Android 子目录只用于物理隔离。逻辑键仍是 custom/<packId>/<modelId>。
        var groups = files.Select(f => f.Replace('\\', '/').Split('/'))
            .Where(p => (p.Length == 3 || (p.Length == 4 && p[1] == "Android")) &&
                        p[0] == CustomTilePack.RootName &&
                        (CustomTilePack.ValidId(p[^2]) || p[^2] == TileSkinPacks.Theme))
            .GroupBy(p => (id: p[^2], nested: p.Length == 4), p => p[^1])
            .OrderByDescending(g => g.Key.nested);
        foreach (var group in groups)
        {
            string id = group.Key.id;
            if (androidPackages.ContainsKey(id)) continue;
            try
            {
                var uri = Folder + (group.Key.nested ? "/Android/" : "/") + id + "/";
                var dir = Path.Combine(Application.temporaryCachePath, "TileSkins-" + Application.buildGUID, id);
                var names = new HashSet<string>(group);
                if (names.Contains(CustomTilePack.Manifest))
                {
                    var bytes = await ReadApk(uri + CustomTilePack.Manifest);
                    if (bytes.Length > 65536) throw new InvalidDataException("清单过大");
                    string json = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                    var header = JsonUtility.FromJson<CustomTilePack>(json);
                    if (header.platform != "Android" || header.unity != Application.unityVersion) continue;
                    string bundle = id == TileSkinPacks.Theme ? TileSkinPacks.Bundle : "tiles_" + id + ".bundle";
                    if (!names.Contains(bundle)) throw new InvalidDataException("缺少 " + bundle);
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, CustomTilePack.Manifest), bytes);
                    var path = Path.Combine(dir, bundle);
                    if (!File.Exists(path) || CustomTilePack.Digest(path) != header.sha256)
                        File.WriteAllBytes(path, await ReadApk(uri + bundle));
                }
                else
                {
                    if (id == TileSkinPacks.Theme) continue;
                    var models = names.Where(n => n.EndsWith(".obj", StringComparison.Ordinal) &&
                        CustomTilePack.ValidId(n.Substring(0, n.Length - 4))).ToArray();
                    if (models.Length < 1 || models.Length > 128) continue;
                    Directory.CreateDirectory(dir);
                    foreach (var obj in models)
                    {
                        File.WriteAllBytes(Path.Combine(dir, obj), await ReadApk(uri + obj));
                        var png = Path.ChangeExtension(obj, ".png");
                        if (names.Contains(png)) File.WriteAllBytes(Path.Combine(dir, png), await ReadApk(uri + png));
                    }
                    if (Directory.GetFiles(dir).Any(p => !names.Contains(Path.GetFileName(p))))
                        throw new InvalidDataException("缓存与 APK 内容不符");
                }
                androidPackages.Add(id, dir);
            }
            catch (Exception e) { Debug.LogWarning($"[CustomTile] 忽略 APK 中的 {id}  {e.Message}"); }
        }
    }
#endif

    public static void ScanDefault()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        foreach (var folder in androidPackages.Values)
            TryAddFolder(folder);
#else
        Scan(Folder);
#endif
    }

#if UNITY_EDITOR
    public static void ScanForBatchCheck(string root)
    {
        if (!Application.isBatchMode || Application.isPlaying) throw new InvalidOperationException("仅限编辑器批处理测试");
        Scan(root);
    }
#endif

    internal static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("不支持链接路径：" + path);
    }

    static void Scan(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            RejectLink(root);
            foreach (var folder in Directory.EnumerateDirectories(root).OrderBy(p => p, StringComparer.Ordinal))
                TryAddFolder(folder);
        }
        catch (Exception e) { Debug.LogWarning($"[CustomTile] 无法扫描 {root}  {e.Message}"); }
    }

    static void TryAddFolder(string folder)
    {
        string name = Path.GetFileName(folder);
        if (name == ".skin-backups" || name == "Android" || name == TileSkinPacks.Theme) return;
        try { AddFolder(folder); }
        catch (Exception e) { Debug.LogWarning($"[CustomTile] 忽略 {folder}  {e.Message}"); }
    }

    static void AddFolder(string folder)
    {
        var packId = Path.GetFileName(folder);
        if (!CustomTilePack.ValidId(packId)) throw new InvalidDataException("无效包 ID");
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("不支持链接目录");
        var json = Path.Combine(folder, CustomTilePack.Manifest);
        CustomTilePack pack = null;
        string[] ids;
        if (File.Exists(json))
        {
            if ((File.GetAttributes(json) & FileAttributes.ReparsePoint) != 0 || new FileInfo(json).Length > 65536) throw new InvalidDataException("清单过大或为链接");
            var text = File.ReadAllText(json);
            pack = JsonUtility.FromJson<CustomTilePack>(text);
            var platform = Application.platform == RuntimePlatform.Android ? "Android" :
                Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor
                    ? "StandaloneWindows64" : null;
            if (pack == null || pack.version != 1 || platform == null || pack.platform != platform ||
                pack.unity != Application.unityVersion || pack.packId != packId || pack.ids == null ||
                pack.ids.Any(id => !CustomTilePack.ValidId(id)) || pack.ids.Distinct().Count() != pack.ids.Length ||
                !File.Exists(Path.Combine(folder, pack.FileName)))
                throw new InvalidDataException("平台、清单、包 ID 或文件不匹配");
            ids = pack.ids;
        }
        else
        {
            ids = Directory.EnumerateFiles(folder, "*.obj").Select(Path.GetFileNameWithoutExtension)
                .Where(CustomTilePack.ValidId).OrderBy(id => id, StringComparer.Ordinal).Take(129).ToArray();
        }
        if (ids.Length < 1 || ids.Length > 128) throw new InvalidDataException("每包支持 1～128 款皮肤");
        for (int index = 0; index < ids.Length; index++)
        {
            string key = ids[index];
            string suffix = packId + "/" + key;
            string id = Prefix + suffix;
            if (sources.ContainsKey(id)) continue;
            // 包自带中文显示名（pack.json 的 displayNames）优先，缺省回退 packId · key
            string display = pack?.displayNames != null && index < pack.displayNames.Length &&
                             !string.IsNullOrEmpty(pack.displayNames[index])
                ? pack.displayNames[index] : packId + " · " + key;
            var entry = new TileSkinCatalog.Entry {
                id = id, address = DirectoryKey + suffix, name = id, displayName = display,
                theme = "Custom", kind = "Model", guid = "", path = DirectoryKey + suffix
            };
            sources.Add(id, new Source { entry = entry, key = key, pack = pack,
                file = Path.Combine(folder, pack?.FileName ?? key + ".obj") });
        }
    }

    // 模板首次选用时才加载，复用同一份网格与材质。所有交给地图的实例都是副本。
    public static GameObject Template(string key)
    {
        if (!(Id(key) is string id) || !sources.TryGetValue(id, out var src) || src.failed) return null;
        if (src.template) return src.template;
        // 笔刷即时取用走纯同步分支，地图加载则提前异步填充同一缓存。
        return LoadTemplate(id, src, false).GetAwaiter().GetResult();
    }

    // 一个包只由一条预载队列打开。散装 OBJ 和非自定义资源走默认队列。
    internal static string PreloadBundle(SkinInfo info)
    {
        var id = Reference(info);
        return id != null && sources.TryGetValue(id, out var src) && src.pack != null ? src.file : null;
    }

    internal static async Task PreloadAsync(string key)
    {
        if (!(Id(key) is string id) || !sources.TryGetValue(id, out var src) || src.failed || src.template)
            return;
        await LoadTemplate(id, src, true);
    }

    static async Task<GameObject> LoadTemplate(string id, Source src, bool preload)
    {
        try
        {
            var directory = Path.GetDirectoryName(src.file);
            RejectLink(Path.GetDirectoryName(directory));
            RejectLink(directory);
            RejectLink(src.file);
            GameObject model;
            if (src.pack != null)
            {
                if (!bundles.TryGetValue(src.file, out var bundle))
                {
                    // 哈希只读取本地文件。所有 Unity 对象和缓存都在主线程访问。
                    string digest = preload ? await Task.Run(() => CustomTilePack.Digest(src.file))
                                            : CustomTilePack.Digest(src.file);
                    if (digest != src.pack.sha256) throw new InvalidDataException("SHA-256 不匹配");
                    if (preload)
                    {
                        var request = AssetBundle.LoadFromFileAsync(src.file);
                        while (!request.isDone) await Task.Yield();
                        bundle = request.assetBundle;
                    }
                    else bundle = AssetBundle.LoadFromFile(src.file);
                    if (!bundle) throw new InvalidDataException("无法打开 AssetBundle");
                    bundles.Add(src.file, bundle);
                }
                if (preload)
                {
                    var request = bundle.LoadAssetAsync<GameObject>(src.key);
                    while (!request.isDone) await Task.Yield();
                    model = request.asset as GameObject;
                }
                else model = bundle.LoadAsset<GameObject>(src.key);
                CustomTilePack.Validate(model);
            }
            else
            {
                if (!holder)
                {
                    holder = new GameObject("CustomTileTemplates") { hideFlags = HideFlags.HideAndDontSave };
                    holder.SetActive(false);
                    if (Application.isPlaying) Object.DontDestroyOnLoad(holder);
                }
                model = CustomTileObj.Load(src.file, holder.transform);
            }
            src.template = model;
            templates.Add(model, src.entry);
            return model;
        }
        catch (Exception e)
        {
            src.failed = true;
            Debug.LogWarning($"[CustomTile] 加载失败 {id}  {e.Message}");
            return null;
        }
    }

    public static GameObject Create(string key)
    {
        var template = Template(key);
        return template ? Object.Instantiate(template) : null;
    }

    internal static void Discard(Object obj)
    {
        if (!obj) return;
        if (Application.isPlaying) Object.Destroy(obj);
        else Object.DestroyImmediate(obj);
    }

    // 仅在会话切换后清理，绘制中的实例还需要模板的共享材质。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void ResetSession()
    {
        foreach (var source in sources.Values)
        {
            if (source.pack != null || !source.template) continue;
            var material = source.template.GetComponent<MeshRenderer>().sharedMaterial;
            Discard(material.mainTexture);
            Discard(material);
            Discard(source.template.GetComponent<MeshFilter>().sharedMesh);
        }
        Discard(holder);
        holder = null;
        foreach (var bundle in bundles.Values) if (bundle) bundle.Unload(true);
        bundles.Clear();
        templates.Clear();
        sources.Clear();
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    static void OnEditorLoad()
    {
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ResetSession;
        UnityEditor.EditorApplication.playModeStateChanged += state =>
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode ||
                state == UnityEditor.PlayModeStateChange.ExitingEditMode) ResetSession();
        };
    }
#endif
}
