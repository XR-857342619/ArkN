using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

/// <summary>按皮肤索引和实际引用分组，保留旧地址和标签。只管理皮肤，不调整整个默认组的打包方式。</summary>
public static class TileSkinPacking
{
    public const string Prefix = "TileSkins_";
    const string Shared = Prefix + "Shared";
    const string Root = "Assets/Bundles/CustomizationModel/";

    // 这两个未被引用的 PNG 副本与材质实际使用的源图逐字节相同。
    // 文件和 .meta 保留。旧地址和旧 GUID 用 Addressables 标签指向唯一的源图。
    static readonly Dictionary<string, string> TextureAliases = new Dictionary<string, string>
    {
        { "9f14cdbaf37998045952faf65d93dbcc", "cda432fe5ff915e4c9c6144e2c1903d4" }, // 交接符文
        { "e5d233b28a98e6345a44c3c6d875f71c", "d1ead48fc94cf3043a0426e3fd3af2e3" }  // 赘生甲壳
    };

    public static bool IsTextureAlias(string guid) => TextureAliases.ContainsKey(guid);

    static string AliasAddress(string guid) => Path.ChangeExtension(AssetDatabase.GUIDToAssetPath(guid), null);

    // 同主题的隐式依赖（例如花海光照图）由 PackTogether 去重。
    // 跨主题共用的地图素材必须有独立条目，否则 SBP 会在各个包内各写一次。
    static SortedDictionary<string, string> Plan()
    {
        var sources = new HashSet<string>(TextureAliases.Values.Select(AssetDatabase.GUIDToAssetPath));
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in TileSkinCatalog.Current.Entries)
        {
            if (!e.path.StartsWith(Root, StringComparison.Ordinal)) continue;
            if (AssetDatabase.AssetPathToGUID(e.path) != e.guid)
                throw new InvalidDataException("皮肤索引与 GUID 不一致 " + e.path);
            var group = Prefix + e.theme;
            foreach (var path in AssetDatabase.GetDependencies(e.path, true))
            {
                if (!path.StartsWith(Root, StringComparison.Ordinal) &&
                    !path.StartsWith("Assets/map/", StringComparison.Ordinal) && !sources.Contains(path)) continue;
                if (path.EndsWith(".cs") || AssetDatabase.IsValidFolder(path)) continue;
                if (owners.TryGetValue(path, out var owner) && owner != group)
                    owners[path] = Shared;
                else owners[path] = group;
            }
        }
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in owners)
            if (pair.Value == Shared || pair.Key.StartsWith(Root, StringComparison.Ordinal) || sources.Contains(pair.Key))
                result.Add(pair.Key, pair.Value);
        if (result.Count == 0) throw new InvalidDataException("未找到地块皮肤，停止分组");
        foreach (var alias in TextureAliases)
        {
            var copy = AssetDatabase.GUIDToAssetPath(alias.Key);
            var source = AssetDatabase.GUIDToAssetPath(alias.Value);
            if (owners.ContainsKey(copy) || !result.ContainsKey(source) || !File.Exists(copy) ||
                !File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(source)))
                throw new InvalidDataException("重复贴图的引用或内容已变更，请复核 " + alias.Key);
        }
        return result;
    }

    [MenuItem("Tools/地图换皮/同步皮肤打包分组")]
    public static void Apply()
    {
        TileSkinCatalog.Invalidate();
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        var plan = Plan();
        // 在创建或移动任何条目之前检查所有权，避免误接管独立配置的组。
        foreach (var path in plan.Keys)
        {
            var old = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path))?.parentGroup;
            if (old != null && old != settings.DefaultGroup && !old.Name.StartsWith(Prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("资源已归属其他分组，请检查 " + path);
        }
        foreach (var alias in TextureAliases.Keys)
        {
            var entry = settings.FindAssetEntry(alias);
            if (entry != null && (entry.parentGroup != settings.DefaultGroup ||
                entry.address != AliasAddress(alias) || entry.labels.Count != 0))
                throw new InvalidOperationException("重复贴图存在自定义打包设置 " + entry.address);
        }
        var groups = new Dictionary<string, AddressableAssetGroup>();
        foreach (var name in plan.Values.Distinct().OrderBy(n => n, StringComparer.Ordinal))
        {
            var group = settings.FindGroup(name) ??
                settings.CreateGroup(name, false, false, false, settings.DefaultGroup.Schemas);
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            if (schema == null || group.ReadOnly)
                throw new InvalidOperationException("无法使用本地皮肤组 " + name);
            schema.IncludeInBuild = true;
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
            schema.IncludeAddressInCatalog = true;
            schema.IncludeGUIDInCatalog = true;
            schema.IncludeLabelsInCatalog = true;
            groups.Add(name, group);
        }

        int changes = 0;
        foreach (var pair in plan)
        {
            var guid = AssetDatabase.AssetPathToGUID(pair.Key);
            var entry = settings.FindAssetEntry(guid);
            var target = groups[pair.Value];
            if (entry != null && entry.parentGroup == target) continue;
            var moved = settings.CreateOrMoveEntry(guid, target, false, false);
            if (entry == null)
                moved.SetAddress(TileSkinCatalog.Current.Find(guid)?.address ?? Path.ChangeExtension(pair.Key, null), false);
            changes++;
        }
        foreach (var pair in TextureAliases)
        {
            var source = settings.FindAssetEntry(pair.Value);
            if (settings.RemoveAssetEntry(pair.Key, false)) changes++;
            if (source.SetLabel(AliasAddress(pair.Key), true, true, false)) changes++;
            if (source.SetLabel(pair.Key, true, true, false)) changes++;
        }
        if (changes > 0)
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
        AssetDatabase.SaveAssetIfDirty(settings.DefaultGroup);
        foreach (var group in groups.Values)
        {
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(group.GetSchema<BundledAssetGroupSchema>());
        }
        AssetDatabase.SaveAssetIfDirty(settings);
        Validate();
        Debug.Log($"[TileSkinPacking] PASS  groups={groups.Count}  entries={plan.Count}  changes={changes}");
    }

    public static void Validate()
    {
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        foreach (var pair in TextureAliases)
        {
            var source = settings.FindAssetEntry(pair.Value);
            if (settings.FindAssetEntry(pair.Key) != null || source == null ||
                !source.labels.Contains(pair.Key) || !source.labels.Contains(AliasAddress(pair.Key)))
                throw new InvalidDataException("重复贴图别名丢失 " + pair.Key);
        }
        foreach (var pair in Plan())
        {
            var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(pair.Key));
            var group = entry?.parentGroup;
            var schema = group?.GetSchema<BundledAssetGroupSchema>();
            if (group == null || group.Name != pair.Value || schema == null || !schema.IncludeInBuild ||
                !schema.IncludeAddressInCatalog || !schema.IncludeGUIDInCatalog || !schema.IncludeLabelsInCatalog ||
                schema.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogether ||
                schema.Compression != BundledAssetGroupSchema.BundleCompressionMode.LZ4)
                throw new InvalidDataException("请同步皮肤打包分组 " + pair.Key + " → " + pair.Value);
        }
    }
}
