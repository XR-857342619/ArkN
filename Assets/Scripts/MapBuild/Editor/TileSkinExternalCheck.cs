using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Object = UnityEngine.Object;

/// <summary>批处理回归。先构建 Win64 主目录，在新进程中验证内置资源或旧版外置包。</summary>
public static class TileSkinExternalCheck
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("[TileSkinExternal] " + message);
    }

    public static void BuildCatalog()
    {
        Require(Application.isBatchMode, "仅限批处理构建");
        UnityEditor.AddressableAssets.Settings.AddressableAssetSettings.BuildPlayerContent(out var result);
        Require(result != null && string.IsNullOrEmpty(result.Error), result?.Error ?? "目录构建失败");
    }

    public static void Run()
    {
        Require(Application.isBatchMode && Application.platform == RuntimePlatform.WindowsEditor,
            "请使用 Windows 批处理模式");
        const string key = Addressables.kAddressablesRuntimeDataPath;
        string old = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
        try
        {
            PlayerPrefs.SetString(key, Addressables.RuntimePath + "/settings.json");
            var init = Addressables.InitializeAsync(false);
            Require(init.WaitForCompletion() != null, "主目录初始化失败");
            try { Verify(); }
            finally { Addressables.Release(init); }
        }
        finally
        {
            if (old == null) PlayerPrefs.DeleteKey(key);
            else PlayerPrefs.SetString(key, old);
        }
    }

    static void Verify()
    {
        var entries = TileSkinPacks.Entries();
        Require(entries.Length > 0, "花海索引为空");
        if (entries.Any(e => Addressables.ResourceLocators.Any(l => l.Locate(e.address, typeof(GameObject), out _))))
        {
            TileSkinPacks.InitializeForBatchCheckAsync(null).GetAwaiter().GetResult();
            Require(TileSkinPacks.Available, "内置花海地址不完整");
            VerifyAssets(entries);
            var map = JsonHelper.FromJson<MapInfo>(File.ReadAllText("Assets/Bundles/Data/Map/Main/二异.txt"));
            int count = 0;
            foreach (var cell in map.GridInfos)
            {
                if (cell?.Skin == null) continue;
                foreach (var info in new[] { cell.Skin }.Concat(cell.SkinExtras ?? new List<SkinInfo>()))
                {
                    if (info == null || TileSkinCatalog.Current.Resolve(info)?.theme != TileSkinPacks.Theme) continue;
                    Require(!TileSkinPacks.Missing(info), "二异中的花海不可用");
                    count++;
                }
            }
            Require(count > 0, "二异没有解析出花海");
            var source = JsonHelper.FromJson<MapInfo>(File.ReadAllText("Assets/Bundles/Data/Map/Main/疠源.txt"));
            int decorations = 0;
            foreach (var unit in source.UnitInfos)
            {
                if (unit.UnitId != "危朽" && unit.UnitId != "崩解") continue;
                string address = MapBuilderUI.UI_MidPage.LegacyDecoration(unit.UnitId);
                Require(address != null && address.Contains("/" + unit.UnitId + "/"), "旧装置解析失败 " + unit.UnitId);
                var handle = Addressables.LoadAssetAsync<GameObject>(address);
                try { Require(handle.WaitForCompletion() != null, "旧装置加载失败 " + address); }
                finally { Addressables.Release(handle); }
                decorations++;
            }
            Require(decorations == 6, "疠源装置样本不匹配");
            foreach (var sample in new[] { map, source })
            {
                foreach (var cell in sample.GridInfos)
                    if (cell?.Skin != null) CheckCell(cell, true);
            }
            Debug.Log($"[TileSkinBuiltIn] PASS skins={entries.Length} references={count} decorations={decorations}");
            return;
        }
        Require(entries.All(e => !Addressables.ResourceLocators.Any(
            l => l.Locate(e.address, typeof(GameObject), out _))), "主包中仍有花海");
        const string target = "StandaloneWindows64";
        var stage = Path.GetFullPath("Library/TileSkinPacks/" + target);
        var manifest = TileSkinPacks.ReadManifest(stage);
        var release = $"Release/TileSkinPacks/{target}/Flowersea-{target}-{manifest.sha256.Substring(0, 12)}.zip";
        var folder = Path.GetFullPath("Library/TileSkinPacks/Check/Flowersea");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, TileSkinPacks.ManifestName);
        TileSkinPacks.InitializeForBatchCheckAsync(Path.Combine(folder, "Absent")).GetAwaiter().GetResult();
        Require(!TileSkinPacks.Available, "缺包仍可用");
        using (var stream = File.OpenRead(release))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var file in new[] { TileSkinPacks.Bundle, TileSkinPacks.ManifestName })
                using (var input = archive.GetEntry("Flowersea/" + file).Open())
                using (var output = File.Create(Path.Combine(folder, file))) input.CopyTo(output);
        }
        string original = File.ReadAllText(path);
        manifest.platform = "Android";
        File.WriteAllText(path, JsonUtility.ToJson(manifest));
        TileSkinPacks.InitializeForBatchCheckAsync(folder).GetAwaiter().GetResult();
        Require(!TileSkinPacks.Available, "平台错误的包被接受");
        manifest.platform = target;
        manifest.sha256 = "bad";
        File.WriteAllText(path, JsonUtility.ToJson(manifest));
        TileSkinPacks.InitializeForBatchCheckAsync(folder).GetAwaiter().GetResult();
        Require(!TileSkinPacks.Available, "摘要错误的包被接受");
        File.WriteAllText(path, original);
        var saved = new List<GridInfo>();
        int maps = 0;
        foreach (var file in Directory.EnumerateFiles("Assets/Bundles/Data/Map", "*.txt", SearchOption.AllDirectories))
        {
            var map = JsonHelper.FromJson<MapInfo>(File.ReadAllText(file));
            if (map?.GridInfos == null) continue;
            int start = saved.Count;
            foreach (var cell in map.GridInfos)
                if (cell?.Skin != null && (TileSkinPacks.Missing(cell.Skin) ||
                    cell.SkinExtras?.Any(TileSkinPacks.Missing) == true))
                    saved.Add(CheckCell(cell, false));
            if (saved.Count > start) maps++;
        }
        Require(maps > 0, "缺少花海旧地图样本");
        var a = TileSkinCatalog.Current.Preset(TileSkinPacks.Theme, 1);
        var b = TileSkinCatalog.Current.Preset("GoldenForest", 1);
        var missing = new SkinInfo { SkinAddress = a.legacyAddresses.First(), TileHidden = true,
            Offset = Vector3.up, MaterialSlots = new List<SkinMaterialSlot> { new SkinMaterialSlot { Material = "old" } } };
        var basic = new SkinInfo { SkinId = b.id, TileHidden = true };
        var only = new MapInfo { GridInfos = new[,] { { new GridInfo { Skin = missing } } } };
        Require(SkinResourcePreloader.Count(only) == 0, "缺包仍在预加载");
        saved.Add(CheckCell(new GridInfo { Skin = missing, SkinExtras = new List<SkinInfo> { missing, basic } }, false));
        saved.Add(CheckCell(new GridInfo { Skin = basic, SkinExtras = new List<SkinInfo> { missing, basic } }, false));
        Debug.Log($"[TileSkinExternal] missing PASS maps={maps} cells={saved.Count - 2} mixed=2");

        TileSkinPacks.InitializeForBatchCheckAsync(folder).GetAwaiter().GetResult();
        Require(TileSkinPacks.Available && SkinResourcePreloader.Count(only) == 1, "挂载失败");
        VerifyAssets(entries);
        foreach (var cell in saved) CheckCell(cell, true);
        Debug.Log($"[TileSkinExternal] PASS skins={entries.Length} presets={entries.Count(e => e.preset > 0)} restored={saved.Count}");
    }

    // 在双平台包已安装的工程中独立运行。按 Android 清单反查 Windows 生成的地图。
    public static void CheckPlatformSaves()
    {
        Require(Application.isBatchMode && !Application.isPlaying, "仅限批处理");
        CustomTileSkins.ScanDefault();
        var cells = new List<GridInfo>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(CustomTileSkins.Folder, "Android"),
                     CustomTilePack.Manifest, SearchOption.AllDirectories))
        {
            var pack = JsonUtility.FromJson<CustomTilePack>(File.ReadAllText(file));
            if (Path.GetFileName(Path.GetDirectoryName(file)) == TileSkinPacks.Theme) continue;
            Require(pack.platform == "Android", file);
            foreach (var key in pack.ids)
            {
                string suffix = pack.packId + "/" + key;
                var id = CustomTileSkins.Prefix + suffix;
                var address = CustomTileSkins.DirectoryKey + suffix;
                Require(CustomTileSkins.Find(id)?.address == address, "Windows 缺少 " + id);
                cells.Add(new GridInfo { Skin = new SkinInfo { SkinId = id, SkinAddress = address },
                    SkinExtras = new List<SkinInfo> { new SkinInfo { SkinAddress = address } } });
            }
        }
        Require(cells.Count > 0, "未安装双端皮肤");
        var map = new MapInfo { GridInfos = new GridInfo[cells.Count, 1] };
        for (int i = 0; i < cells.Count; i++) map.GridInfos[i, 0] = cells[i];
        var restored = JsonHelper.FromJson<MapInfo>(JsonHelper.ToJson(map));
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = restored.GridInfos[i, 0];
            var id = cells[i].Skin.SkinId;
            Require(CustomTileSkins.Reference(cell.Skin) == id &&
                TileSkinCatalog.Current.Resolve(cell.SkinExtras[0])?.id == id, "存档引用变化 " + id);
        }
        Debug.Log($"[TileSkinSaves] PASS models={cells.Count}");
    }

    static void VerifyAssets(TileSkinCatalog.Entry[] entries)
    {
        foreach (var e in entries)
        {
            var asset = Addressables.LoadAssetAsync<GameObject>(e.address);
            var go = asset.WaitForCompletion();
            Require(go != null && go.name == e.name, "加载失败 " + e.id);
            foreach (var renderer in go.GetComponentsInChildren<MeshRenderer>(true))
                Require(renderer.sharedMaterials.All(m => m != null && m.shader != null), "材质缺失 " + e.id);
            Addressables.Release(asset);
        }
    }

    static GridInfo CheckCell(GridInfo source, bool installed)
    {
        var root = new GameObject("Grid");
        var grid = root.AddComponent<MapGrid>();
        grid.go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        grid.go.transform.SetParent(root.transform, false);
        var data = root.AddComponent<GridSkinData>();
        var catalog = TileSkinCatalog.Current;
        var layers = new[] { source.Skin }.Concat(source.SkinExtras ?? new List<SkinInfo>()).Select(catalog.Copy).ToArray();
        try
        {
            data.Data = layers[0].Clone();
            data.ReapplyFromData();
            foreach (var extra in layers.Skip(1)) data.AddExtraFromData(extra);
            data.RestoreSkinLayers();
            data.OnTileRebuilt();
            Require(data.SkinLayerCount == layers.Length && grid.go.GetComponent<Collider>().enabled, "层数或碰撞异常");
            Require(grid.go.GetComponent<Renderer>().enabled == (!source.Skin.TileHidden || TileSkinPacks.Missing(source.Skin)),
                "基础地块显隐错误 " + source.Skin.SkinAddress);
            var map = new MapInfo { GridInfos = new[,] { { new GridInfo { SurfaceId = "keep" } } } };
            Require(GridSkinData.SyncSkinsToGridInfos(map.GridInfos, new[] { grid }) == 1, "同步失败");
            var cell = JsonHelper.FromJson<MapInfo>(JsonHelper.ToJson(map)).GridInfos[0, 0];
            Require(cell.SurfaceId == "keep", "SurfaceId 变化");
            for (int i = 0; i < layers.Length; i++)
            {
                var info = i == 0 ? cell.Skin : cell.SkinExtras[i - 1];
                Require(info.SkinId == layers[i].SkinId, "层次错位");
                if (TileSkinPacks.Missing(layers[i]))
                    Require(JsonHelper.ToJson(info) == JsonHelper.ToJson(layers[i]), "缺包丢失皮肤数据 " + info.SkinId);
                if (installed && catalog.Resolve(info)?.preset > 0)
                    Require(data.GetSkinChildAt(i).GetComponentInChildren<Renderer>(true) != null, "预设未恢复");
            }
            return cell;
        }
        finally
        {
            foreach (var child in data.GetSkinChildren()) Addressables.ReleaseInstance(child);
            Object.DestroyImmediate(root);
        }
    }
}
