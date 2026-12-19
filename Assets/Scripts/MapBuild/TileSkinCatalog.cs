using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>只处理资源身份。皮肤坐标、材质快照与地块判定均由原有系统维护。</summary>
public sealed class TileSkinCatalog
{
    [Serializable]
    public sealed class Entry
    {
        public string id, name, displayName, theme, kind, guid, path, address;
        public string[] legacyAddresses;
        // 0 无预设，1..4 对应地编的四个基础地块槽。
        public int preset;
        // 章节/活动归属（来自 ArknightsGameData 对照表）。旧索引没有这三个字段时为空，不影响解析。
        public string group, groupName, groupShort;
    }

    [Serializable]
    private sealed class CatalogFile
    {
        public int version;
        public Entry[] entries;
    }

    private static TileSkinCatalog current;
#if UNITY_EDITOR
    public static void Invalidate() => current = null;
#endif

    public static TileSkinCatalog Current
    {
        get
        {
            if (current != null) return current;
            var source = Resources.Load<TextAsset>("TileSkinCatalog");
            var file = source != null ? JsonUtility.FromJson<CatalogFile>(source.text) : null;
            if (file == null || file.version != 1 || file.entries == null)
                Debug.LogError("[TileSkinCatalog] 缺少或无法识别皮肤索引，将使用原存档键。");
            return current = new TileSkinCatalog(file?.version == 1 ? file.entries : null);
        }
    }

    private readonly Dictionary<string, Entry> keys = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Entry> presets = new Dictionary<string, Entry>();
    public IReadOnlyList<Entry> Entries { get; }

    public TileSkinCatalog(Entry[] entries)
    {
        Entries = entries ?? Array.Empty<Entry>();
        foreach (var e in Entries)
        {
            keys.Add(e.guid, e);
            keys.Add(e.id, e);
            keys.Add(e.name, e);
            keys.Add(e.address, e);
            if (e.preset > 0) presets.Add(e.theme + "/" + e.preset, e);
        }
        foreach (var e in Entries)
        {
            // 同名 FBX、Prefab 可以共存，保留带扩展名的精确键。
            keys.Add(e.path, e);
            Alias(Key(e.path), e);
            Alias(System.IO.Path.GetFileNameWithoutExtension(e.path), e);
            foreach (var address in e.legacyAddresses ?? Array.Empty<string>())
            {
                Alias(address, e);
                Alias(address + System.IO.Path.GetExtension(e.path), e);
                Alias(address.Substring(address.LastIndexOf('/') + 1), e);
            }
        }
    }

    static string Key(string raw)
    {
        var key = raw.Replace('\\', '/');
        string ext = System.IO.Path.GetExtension(key);
        if (ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".fbx", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".obj", StringComparison.OrdinalIgnoreCase))
            return key.Substring(0, key.Length - ext.Length);
        return key;
    }

    // 旧版本有重名模型，也曾将同一地址分配给两个 GUID。冲突项不能按遍历顺序取第一个。
    void Alias(string key, Entry e)
    {
        if (!keys.TryGetValue(key, out var previous)) keys.Add(key, e);
        else if (previous != e) keys[key] = null;
    }

    public Entry Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        key = key.Replace('\\', '/');
        if (keys.TryGetValue(key, out var exact)) return exact;
        if (CustomTileSkins.IsCustom(key)) return CustomTileSkins.Find(key);
        return keys.TryGetValue(Key(key), out var e) ? e : null;
    }

    public Entry Preset(string theme, int slot)
    {
        presets.TryGetValue(theme + "/" + slot, out var e);
        return e;
    }

    public Entry Resolve(SkinInfo skin)
    {
        if (skin == null) return null;
        // 自定义资源只按独立命名空间查找。即使卸包也不回退到可能重名的内置资源。
        var custom = CustomTileSkins.Reference(skin);
        if (custom != null) return CustomTileSkins.Find(custom);
        var e = Find(skin.SkinGuid) ?? Find(skin.SkinId);
        if (e != null) return e;
        // 外部自定义路径及歧义路径都不能因短名相同而被另一个主题接管。
        return Find(string.IsNullOrEmpty(skin.SkinAddress) ? skin.SkinName : skin.SkinAddress);
    }

    public bool Bind(SkinInfo skin)
    {
        var e = Resolve(skin);
        if (e == null || (skin.SkinId == e.id && skin.SkinGuid == e.guid &&
            skin.SkinName == e.name && skin.SkinAddress == e.address)) return false;
        skin.SkinId = e.id;
        skin.SkinGuid = e.guid;
        skin.SkinName = e.name;
        skin.SkinAddress = e.address;
        return true;
    }

    public SkinInfo Copy(SkinInfo source)
    {
        var copy = source.Clone();
        Bind(copy);
        return copy;
    }
}
