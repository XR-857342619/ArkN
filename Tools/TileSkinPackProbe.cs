// 仅复制到隔离项目 P20Test/Assets/Editor 后用批处理执行。两个方法分别在独立进程运行。
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;

public static class TileSkinPackProbe
{
    const string Theme = "GoldenForest";
    const string Property = "TileSkinPackProbe.Root";
    const string Runtime = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}";
    static string Root => Path.GetFullPath("../ExternalSkinTest/" + Theme).Replace('\\', '/');

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static void Guard()
    {
        Require(Application.isBatchMode && Application.dataPath.EndsWith("/P20Test/Assets") &&
                EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "仅限隔离的 Win64 P20Test 测试工程");
    }

    static void BuildContent()
    {
        AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult res);
        Require(string.IsNullOrEmpty(res.Error), res.Error);
    }

    public static void Build()
    {
        Guard();
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        var enabled = settings.groups.Select(g => g.GetSchema<BundledAssetGroupSchema>())
            .Where(s => s != null && s.IncludeInBuild).ToArray();
        var theme = settings.FindGroup("TileSkins_" + Theme).GetSchema<BundledAssetGroupSchema>();
        Require(enabled.Contains(theme), "缺少目标组");
        var naming = settings.ShaderBundleNaming;
        var custom = settings.ShaderBundleCustomNaming;
        try
        {
            foreach (var schema in enabled) schema.IncludeInBuild = schema == theme;
            settings.ShaderBundleNaming = ShaderBundleNaming.Custom;
            settings.ShaderBundleCustomNaming = "probegoldenforest";
            BuildContent();

            var dir = Path.GetFullPath(Addressables.BuildPath);
            var catalog = JObject.Parse(File.ReadAllText(Path.Combine(dir, "catalog.json")));
            int count = 0;
            foreach (var token in catalog["m_InternalIds"].Children<JValue>())
            {
                var id = token.ToString().Replace('\\', '/');
                if (!id.EndsWith(".bundle")) continue;
                Require(id.StartsWith(Runtime + "/") && !id.Contains(".."), id);
                var rel = id.Substring(Runtime.Length + 1);
                var dest = Root + "/" + rel;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(Path.Combine(dir, rel), dest, true);
                token.Value = "{" + Property + "}/" + rel;
                count++;
            }
            Require(count > 0, "空包");
            File.WriteAllText(Root + "/catalog.json", catalog.ToString(Formatting.None));
            var entries = TileSkinCatalog.Current.Entries.Where(e => e.theme == Theme).ToArray();
            File.WriteAllText(Root + "/skins.json", JsonConvert.SerializeObject(entries));
            foreach (var schema in enabled) schema.IncludeInBuild = schema != theme;
            settings.ShaderBundleNaming = naming;
            settings.ShaderBundleCustomNaming = custom;
            BuildContent();
            Debug.Log($"[PackProbe] built host + {entries.Length} external skins, bundles={count}");
        }
        finally
        {
            settings.ShaderBundleNaming = naming;
            settings.ShaderBundleCustomNaming = custom;
            foreach (var schema in enabled) schema.IncludeInBuild = true;
            AssetDatabase.SaveAssets();
        }
    }

    static bool Present(TileSkinCatalog.Entry e) =>
        Addressables.ResourceLocators.Any(loc => loc.Locate(e.address, typeof(GameObject), out _));

    static void CheckTexture(string oldGuid, string guid)
    {
        var source = Addressables.LoadAssetAsync<Texture2D>(guid);
        var alias = Addressables.LoadAssetAsync<Texture2D>(oldGuid);
        var path = Addressables.LoadAssetAsync<Texture2D>(Path.ChangeExtension(AssetDatabase.GUIDToAssetPath(oldGuid), null));
        var tex = source.WaitForCompletion();
        Require(tex != null && alias.WaitForCompletion() == tex && path.WaitForCompletion() == tex, oldGuid);
        Addressables.Release(path);
        Addressables.Release(alias);
        Addressables.Release(source);
    }

    public static void Verify()
    {
        Guard();
        var all = TileSkinCatalog.Current.Entries;
        var host = all.Where(e => e.theme != Theme && e.path.StartsWith("Assets/Bundles/CustomizationModel/")).ToArray();
        var extra = JsonConvert.DeserializeObject<TileSkinCatalog.Entry[]>(File.ReadAllText(Root + "/skins.json"));
        var merged = new TileSkinCatalog(host.Concat(extra).ToArray());
        const string pref = Addressables.kAddressablesRuntimeDataPath;
        var previous = PlayerPrefs.HasKey(pref) ? PlayerPrefs.GetString(pref) : null;
        PlayerPrefs.SetString(pref, Addressables.RuntimePath + "/settings.json");
        var init = Addressables.InitializeAsync(false);
        try
        {
            Require(init.WaitForCompletion() != null, "初始化失败");
        }
        finally
        {
            if (previous == null) PlayerPrefs.DeleteKey(pref);
            else PlayerPrefs.SetString(pref, previous);
        }
        Debug.Log($"[PackProbe] {init.Result.LocatorId} found={host.Count(Present)}/{host.Length} extra={extra.Count(Present)}");
        Require(host.All(Present) && !extra.Any(Present), "主包范围错误 " + host.FirstOrDefault(e => !Present(e))?.address);
        CheckTexture("9f14cdbaf37998045952faf65d93dbcc", "cda432fe5ff915e4c9c6144e2c1903d4");
        CheckTexture("e5d233b28a98e6345a44c3c6d875f71c", "d1ead48fc94cf3043a0426e3fd3af2e3");
        Debug.Log("[PackProbe] host only + texture aliases PASS");
        AddressablesRuntimeProperties.SetPropertyValue(Property, Root);
        var handle = Addressables.LoadContentCatalogAsync(Root + "/catalog.json", false);
        var locator = handle.WaitForCompletion();
        Require(locator != null && extra.All(Present), "外部目录未生效");
        int legacy = 0;
        foreach (var e in host.Concat(extra))
        {
            var key = e.address;
            if (e.theme == Theme)
            {
                Require(locator.Locate(key, typeof(GameObject), out var locs) &&
                    locs[0].Dependencies.Any(d => d.InternalId.Replace('\\', '/').StartsWith(Root + "/")), key);
                foreach (var old in e.legacyAddresses ?? Array.Empty<string>())
                {
                    var info = new SkinInfo { SkinAddress = old };
                    key = GridSkinData.BuildLoadKeys(info).First();
                    Require(merged.Resolve(info)?.id == e.id && key == e.address, old);
                    legacy++;
                }
            }
            var asset = Addressables.LoadAssetAsync<GameObject>(key);
            var go = asset.WaitForCompletion();
            Require(go != null, key);
            if (e.theme == Theme)
            {
                Require(go.name == e.name, e.id);
                foreach (var renderer in go.GetComponentsInChildren<MeshRenderer>(true))
                    Require(renderer.sharedMaterials.All(m => m != null && m.shader != null), e.id);
            }
            Addressables.Release(asset);
        }
        Addressables.RemoveResourceLocator(locator);
        Addressables.Release(handle);
        Require(!extra.Any(Present) && host.All(Present), "卸载后目录异常");
        Addressables.Release(init);
        Debug.Log($"[PackProbe] PASS host={host.Length} extra={extra.Length} legacy={legacy} detached=true");
    }
}
