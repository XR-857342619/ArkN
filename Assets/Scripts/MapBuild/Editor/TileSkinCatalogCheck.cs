using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;

public static class TileSkinCatalogCheck
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("[TileSkinCatalog] " + message);
    }

    [MenuItem("Tools/地图换皮/校验皮肤索引与旧地图")]
    public static void Run()
    {
        TileSkinCatalog.Invalidate();
        TileSkinPacking.Validate();
        var catalog = TileSkinCatalog.Current;
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        var addresses = settings.groups.Where(g => g != null).SelectMany(g => g.entries)
            .ToLookup(e => e.address, StringComparer.OrdinalIgnoreCase);
        var labels = new HashSet<string>();
        foreach (var e in catalog.Entries)
        {
            Require(labels.Add(e.displayName), "中文名重复 " + e.displayName);
            Require(Regex.IsMatch(e.name, @"^Tile_[A-Za-z]+_[A-Za-z]+_\d{3}$") &&
                e.name.StartsWith("Tile_" + e.theme + "_" + e.kind + "_"), "命名不规范 " + e.name);
            Require(AssetDatabase.GUIDToAssetPath(e.guid) == e.path, "GUID 路径不匹配 " + e.path);
            var matches = addresses[e.address].ToList();
            Require(matches.Count == 1 && matches[0].guid == e.guid, "地址未注册或冲突 " + e.address);
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(e.path);
            Require(go != null, "资源无法加载 " + e.path);
            if (e.kind != "Environment" && e.kind != "Model")
                Require(go.name == e.name && Path.GetFileNameWithoutExtension(e.path) == e.name,
                    "根节点或文件未规范命名 " + e.path);
        }
        foreach (var file in Directory.EnumerateFiles("Assets/Bundles/CustomizationModel", "*", SearchOption.AllDirectories))
        {
            var path = file.Replace('\\', '/');
            if (Path.GetDirectoryName(file).Replace('\\', '/') == "Assets/Bundles/CustomizationModel") continue;
            if (Regex.IsMatch(path, @"\.(prefab|fbx|obj)$", RegexOptions.IgnoreCase))
                Require(catalog.Find(path)?.path == path, "索引遗漏 " + path);
        }
        Debug.Log("[TileSkinCatalog] " + ValidateMaps(catalog));
    }

    public static string ValidateMaps(TileSkinCatalog catalog)
    {
        foreach (var entry in catalog.Entries)
        {
            foreach (var key in new[] {entry.id, entry.guid, entry.name, entry.address, entry.path})
                Require(catalog.Find(key) == entry, "索引键冲突 " + key);
            Require(catalog.Resolve(new SkinInfo { SkinId = entry.id }) == entry, "无法仅按 ID 还原 " + entry.id);
        }
        foreach (var theme in new[] {"Flowersea", "GoldenForest"})
            for (int slot = 1; slot <= 4; slot++)
                Require(catalog.Preset(theme, slot)?.kind == (slot <= 2 ? "Ground" : "High"), "预设错误 " + theme + slot);
        Require(catalog.Find("high1") == null, "重名短键必须保持歧义");
        Require(catalog.Find("Assets/Bundles/DungeonTile/blender/treesea/done/high1") == null,
            "历史上指向多个模型的旧地址不应自动匹配");
        Require(catalog.Find(@"Assets\Bundles\DungeonTile\blender\treesea\done\ground1.prefab")?.theme == "Treesea",
            "历史目录或扩展名解析失败");
        var custom = new SkinInfo { SkinAddress = "Custom/ground1", SkinName = "ground1" };
        Require(!catalog.Bind(custom) && GridSkinData.BuildLoadKeys(custom).First() == custom.SkinAddress,
            "不应覆盖外部自定义地址");

        int maps = 0, count = 0, changed = 0;
        foreach (string file in Directory.EnumerateFiles("Assets/Bundles/Data/Map", "*.txt", SearchOption.AllDirectories))
        {
            var map = JsonHelper.FromJson<MapInfo>(File.ReadAllText(file));
            maps++;
            if (map.GridInfos == null) continue;
            var expected = new List<string>();
            foreach (var skin in Layers(map))
            {
                var entry = catalog.Resolve(skin);
                string where = file + " " + skin.SkinAddress;
                var external = CustomTileSkins.Reference(skin);
                if (external != null)
                {
                    var parts = external.Split('/');
                    Require(CustomTilePack.ValidId(parts[1]) && CustomTilePack.ValidId(parts[2]) &&
                        (string.IsNullOrEmpty(skin.SkinId) || skin.SkinId == external) &&
                        (string.IsNullOrEmpty(skin.SkinAddress) || skin.SkinAddress.Replace('\\', '/') ==
                         CustomTileSkins.DirectoryKey + parts[1] + "/" + parts[2]), "自定义皮肤身份冲突 " + where);
                    Require(!GridSkinData.BuildLoadKeys(skin).Any(), "自定义皮肤不应回退至内置地址 " + where);
                    expected.Add(JsonHelper.ToJson(skin));
                    count++;
                    continue;
                }
                Require(entry != null && (string.IsNullOrEmpty(skin.SkinGuid) || skin.SkinGuid == entry.guid),
                    "旧引用无法唯一匹配 " + where);
                Require(GridSkinData.BuildLoadKeys(skin).First() == entry.address, "加载地址错误 " + where);
                var before = JObject.Parse(JsonHelper.ToJson(skin));
                var copy = catalog.Copy(skin);
                Require(copy.SkinId == entry.id && copy.SkinAddress == entry.address && !catalog.Bind(copy),
                    "迁移不稳定 " + where);
                if (skin.SkinAddress != copy.SkinAddress) changed++;
                catalog.Bind(skin);
                var after = JObject.Parse(JsonHelper.ToJson(skin));
                foreach (var field in new[] { "SkinId", "SkinName", "SkinAddress", "SkinGuid" })
                {
                    before.Remove(field);
                    after.Remove(field);
                }
                Require(JToken.DeepEquals(before, after), "除身份以外的字段发生变化 " + where);
                expected.Add(JsonHelper.ToJson(copy));
                count++;
            }
            var restored = JsonHelper.FromJson<MapInfo>(JsonHelper.ToJson(map));
            Require(Layers(restored).Select(JsonHelper.ToJson).SequenceEqual(expected), "保存再读取后皮肤发生变化 " + file);
        }
        Require(count > 0, "未检测到任何地图皮肤");
        return $"PASS  entries={catalog.Entries.Count}  maps={maps}  references={count}  addressChanges={changed}";
    }

    static IEnumerable<SkinInfo> Layers(MapInfo map)
    {
        foreach (var cell in map.GridInfos)
        {
            if (cell?.Skin?.HasReference() == true) yield return cell.Skin;
            if (cell?.SkinExtras == null) continue;
            foreach (var layer in cell.SkinExtras)
                if (layer?.HasReference() == true) yield return layer;
        }
    }

    [MenuItem("Tools/地图换皮/导出皮肤盘点表")]
    public static void Export()
    {
        Run();
        var lines = new List<string> {
            "# 地块皮肤盘点表", "",
            "由 Unity 菜单 `Tools → 地图换皮 → 导出皮肤盘点表` 生成。详见[命名和兼容规则](29-地块皮肤资源索引.md)。",
            "",
            "尺寸按预制体网格包围盒和默认变换估算，单位为格。单格候选沿用四类换装的 X、Z 尺寸范围 0.60～1.32，尚需核对造型。材质数按不同材质统计。旧名列列出历史地址末段。", "",
            "| 显示名 | 规范名 | 旧名 | X × Y × Z | 材质数 | 检查 |",
            "|---|---|---|---|---:|---|"
        };
        foreach (var e in TileSkinCatalog.Current.Entries)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(e.path);
            var materials = new HashSet<Material>();
            var bounds = new Bounds();
            bool first = true;
            var warnings = new HashSet<string>();
            foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh :
                    renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) { warnings.Add("缺网格"); continue; }
                if (renderer.sharedMaterials.Length == 0) warnings.Add("缺材质");
                foreach (var mat in renderer.sharedMaterials)
                {
                    if (mat == null || mat.shader == null || mat.shader.name == "Hidden/InternalErrorShader")
                        warnings.Add("材质或着色器异常");
                    else materials.Add(mat);
                }
                var b = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var p = renderer.transform.TransformPoint(new Vector3((i & 1) == 0 ? b.min.x : b.max.x,
                        (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z));
                    if (first) bounds = new Bounds(p, Vector3.zero);
                    else bounds.Encapsulate(p);
                    first = false;
                }
            }
            var v = bounds.size;
            if (first) warnings.Add(e.kind == "Environment" ? "环境控制" :
                e.kind == "Effect" ? "特效挂点" : e.kind == "Empty" ? "空白占位" : "无网格");
            string size = first ? "—" : FormattableString.Invariant($"{v.x:F2} × {v.y:F2} × {v.z:F2}");
            string status = warnings.Count > 0 ? string.Join("、", warnings.OrderBy(x => x)) :
                v.x >= .6f && v.x <= 1.32f && v.z >= .6f && v.z <= 1.32f ? "单格候选" : "自由摆放";
            var old = e.legacyAddresses.Select(Path.GetFileName).Distinct().ToList();
            if (old.Count == 0) old.Add(Path.GetFileNameWithoutExtension(e.path));
            lines.Add($"| {e.displayName} | `{e.name}` | {string.Join("、", old)} | {size} | {materials.Count} | {status} |");
        }
        File.WriteAllLines("Docs/开发者文档/地块皮肤盘点表.md", lines, new System.Text.UTF8Encoding(false));
    }
}
