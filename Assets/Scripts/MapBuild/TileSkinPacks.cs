using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

/// <summary>花海扩展只提供模型。资源身份、可注册的地址以及加载器都由主程序决定。</summary>
public static class TileSkinPacks
{
    public const string Theme = "Flowersea";
    public const string Bundle = "flowersea.bundle";
    public const string ManifestName = "pack.json";
    public const int Format = 1;
    public static string Folder => Path.Combine(CustomTileSkins.Folder, Theme);

    [Serializable]
    public sealed class Manifest
    {
        public int version;
        public string theme, platform, unity, sha256;
        public string[] ids;
    }

    public static TileSkinCatalog.Entry[] Entries() => TileSkinCatalog.Current.Entries
        .Where(e => e.theme == Theme).OrderBy(e => e.id, StringComparer.Ordinal).ToArray();

    public static string Digest(string file)
    {
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
    }

    // 编辑器原始资源模式允许直接选取资产，使用已构建目录时以实际挂载结果为准。
    public static bool Available { get; private set; } = Application.isEditor;
    public static bool Missing(SkinInfo info)
    {
        if (info == null) return false;
        var id = CustomTileSkins.Reference(info);
        return id != null ? CustomTileSkins.Find(id) == null :
            !Available && TileSkinCatalog.Current.Resolve(info)?.theme == Theme;
    }

    public static Task InitializeAsync()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        return MountAsync(CustomTileSkins.AndroidFolder(Theme));
#else
        return MountAsync(Folder);
#endif
    }

#if UNITY_EDITOR
    public static Task InitializeForBatchCheckAsync(string folder)
    {
        if (!Application.isBatchMode || Application.isPlaying) throw new InvalidOperationException("仅限编辑器批处理测试");
        return MountAsync(folder);
    }
#endif

    static async Task MountAsync(string folder)
    {
        Available = false;
        try
        {
            if (HasBuiltInTheme())
            {
                Available = true;
                return;
            }
            if (Directory.Exists(folder))
            {
                CustomTileSkins.RejectLink(Path.GetDirectoryName(folder));
                CustomTileSkins.RejectLink(folder);
            }
            var manifest = folder == null ? null : ReadManifest(folder);
            if (manifest == null)
            {
                Debug.Log($"[TileSkinPacks] 未安装花海，使用基础地块。安装位置 {folder}");
                return;
            }
            string file = Path.Combine(folder, Bundle);
            CustomTileSkins.RejectLink(file);
            // 客户端在后台校验大文件，批处理回归在编辑模式使用同步路径。
            var hash = Application.isPlaying ? await Task.Run(() => Digest(file)) : Digest(file);
            Register(folder, manifest, hash);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[TileSkinPacks] 花海包不可用，保留地图数据并使用基础地块。{folder}  {e.Message}");
        }
    }

    // 旧版内置包和编辑器 Fast Mode 优先。只覆盖完整主题，避免与已有地址混用。
    static bool HasBuiltInTheme()
    {
        var entries = Entries();
        return entries.Length > 0 && entries.All(e =>
            Addressables.ResourceLocators.Any(l => l.Locate(e.address, typeof(GameObject), out _)));
    }

    public static Manifest ReadManifest(string folder)
    {
        var path = Path.Combine(folder, ManifestName);
        if (!File.Exists(path)) return null;
        CustomTileSkins.RejectLink(path);
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("清单过大");
        return JsonUtility.FromJson<Manifest>(File.ReadAllText(path));
    }

    static void Register(string folder, Manifest manifest, string hash)
    {
        var entries = Entries();
        string platform = Application.platform == RuntimePlatform.Android ? "Android" :
            Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.WindowsPlayer
                ? "StandaloneWindows64" : null;
        if (manifest == null || manifest.version != Format || manifest.theme != Theme || platform == null ||
            manifest.platform != platform || manifest.unity != Application.unityVersion || entries.Length == 0 ||
            manifest.ids == null || !entries.Select(e => e.id).SequenceEqual(manifest.ids))
            throw new InvalidDataException("清单、平台、Unity 版本或皮肤列表不匹配");
        if (string.IsNullOrEmpty(hash) || hash != manifest.sha256)
            throw new InvalidDataException("花海包 SHA-256 校验失败");
        var location = new ResourceLocationBase(Bundle, Path.GetFullPath(Path.Combine(folder, Bundle)),
            typeof(AssetBundleProvider).FullName, typeof(IAssetBundleResource))
        {
            Data = new AssetBundleRequestOptions { BundleName = Bundle }
        };
        var map = new ResourceLocationMap("TileSkinPacks/" + Theme);
        foreach (var e in entries)
        {
            if (Addressables.ResourceLocators.Any(l => l.Locate(e.address, typeof(GameObject), out _) ||
                                                       l.Locate(e.guid, typeof(GameObject), out _)))
                throw new InvalidDataException("皮肤地址冲突 " + e.id);
            var asset = new ResourceLocationBase(e.address, e.id, typeof(BundledAssetProvider).FullName,
                typeof(GameObject), location);
            map.Add(e.address, asset);
            map.Add(e.guid, asset);
        }
        Addressables.AddResourceLocator(map);
        Available = true;
        Debug.Log($"[TileSkinPacks] 已挂载花海 {entries.Length} 项  {folder}");
    }
}
