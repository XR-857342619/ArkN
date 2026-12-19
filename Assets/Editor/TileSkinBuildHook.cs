#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>在 ArkFx 生成 filelist.txt 之前隔离非目标平台皮肤；不改变存档 ID 和包目录名。</summary>
public sealed class TileSkinBuildHook : IPreprocessBuildWithReport, IPostprocessBuildWithReport
{
    const string Android = "Android", Windows = "StandaloneWindows64";
    static string Root => Path.Combine(Application.streamingAssetsPath, CustomTilePack.RootName);
    static string Swap => Path.GetFullPath("Library/TileSkinBuildSwap");
    static string State => Path.Combine(Swap, "pending.json");
    public int callbackOrder => -100;

    [Serializable] sealed class Journal { public string[] names; }

    public void OnPreprocessBuild(BuildReport report)
    {
        Isolate(report.summary.platform);
    }

    public void OnPostprocessBuild(BuildReport report)
    {
        Restore(); // ArkFx 的后处理接着刷新文件清单
    }

    [InitializeOnLoadMethod]
    static void RegisterRecovery()
    {
        // 取消、编译失败或编辑器退出时可能没有后处理回调。
        EditorApplication.update -= RecoverWhenIdle;
        EditorApplication.update += RecoverWhenIdle;
    }

    static void RecoverWhenIdle()
    {
        if (BuildPipeline.isBuildingPlayer) return;
        EditorApplication.update -= RecoverWhenIdle;
        if (File.Exists(State)) Recover();
    }

    [MenuItem("Tools/地图换皮/恢复构建隔离的皮肤包")]
    static void Recover()
    {
        if (BuildPipeline.isBuildingPlayer) throw new InvalidOperationException("正在构建，不能提前恢复");
        Restore();
        ArkFxBuildHook.RegenerateFileList();
        AssetDatabase.Refresh();
    }

    static void NoLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new BuildFailedException("皮肤路径不能是链接：" + path);
    }

    static CustomTilePack Read(string dir)
    {
        NoLink(dir);
        string file = Path.Combine(dir, CustomTilePack.Manifest);
        if (!File.Exists(file))
        {
            if (Directory.GetFiles(dir, "*.bundle").Length > 0)
                throw new BuildFailedException("皮肤缺少 pack.json：" + dir);
            return null; // OBJ 等跨平台资源
        }
        NoLink(file);
        if (new FileInfo(file).Length > 65536) throw new BuildFailedException("清单过大：" + file);
        var pack = JsonUtility.FromJson<CustomTilePack>(File.ReadAllText(file));
        string id = Path.GetFileName(dir);
        // 花海使用 theme 字段，按目录名匹配。
        if (pack == null || (pack.platform != Windows && pack.platform != Android) ||
            (id != TileSkinPacks.Theme && (pack.packId != id || !CustomTilePack.ValidPackId(id))) ||
            pack.ids == null || pack.ids.Length == 0 || pack.ids.Distinct().Count() != pack.ids.Length)
            throw new BuildFailedException("无效的平台或皮肤清单：" + file);
        string bundle = Path.Combine(dir, id == TileSkinPacks.Theme ? TileSkinPacks.Bundle : pack.FileName);
        if (!File.Exists(bundle)) throw new BuildFailedException("缺少皮肤包：" + bundle);
        if (Directory.GetFiles(dir, "*.bundle").Length != 1)
            throw new BuildFailedException("皮肤目录包含额外的 bundle：" + dir);
        NoLink(bundle);
        return pack;
    }

    internal static bool IsAndroidPackage(string dir) => Read(dir)?.platform == Android;

    static IEnumerable<string> Exclusions(bool android)
    {
        string mobile = Path.Combine(Root, Android);
        var variants = new Dictionary<string, CustomTilePack>(StringComparer.Ordinal);
        if (Directory.Exists(mobile))
        {
            NoLink(mobile);
            if (File.Exists(Path.Combine(mobile, CustomTilePack.Manifest)))
                throw new BuildFailedException("Android 是平台子目录，不能直接作为包 ID");
            foreach (var dir in Directory.GetDirectories(mobile))
            {
                var pack = Read(dir);
                if (pack == null || pack.platform != Android)
                    throw new BuildFailedException("Android 子目录只能放 Android 包：" + dir);
                variants.Add(Path.GetFileName(dir), pack);
            }
            if (!android) yield return Android;
        }
        foreach (var dir in Directory.GetDirectories(Root))
        {
            var id = Path.GetFileName(dir);
            if (id == Android) continue;
            if (id == ".skin-backups") { yield return id; continue; }
            var pack = Read(dir);
            if (variants.TryGetValue(id, out var other))
            {
                if (pack == null || pack.platform != Windows ||
                    !pack.ids.SequenceEqual(other.ids) ||
                    !(pack.displayNames ?? Array.Empty<string>()).SequenceEqual(other.displayNames ?? Array.Empty<string>()))
                    throw new BuildFailedException("两端皮肤 ID 或显示名不匹配：" + id);
            }
            if (pack != null && pack.platform != (android ? Android : Windows)) yield return id;
        }
    }

    internal static void Isolate(BuildTarget target)
    {
        Restore();
        if (!Directory.Exists(Root)) return;
        NoLink(Root);
        var names = Exclusions(target == BuildTarget.Android).ToArray();
        if (names.Length == 0) return;
        Directory.CreateDirectory(Swap);
        NoLink(Swap);
        if (Directory.EnumerateFileSystemEntries(Swap).Any())
            throw new BuildFailedException("存在未识别的隔离文件，请检查 " + Swap);
        foreach (var name in names)
        {
            var path = Path.Combine(Root, name);
            NoLink(path);
            if (File.Exists(path + ".meta")) NoLink(path + ".meta");
        }
        // 先记录完整计划，恢复时仅移动确实已经暂存的条目，禁止覆盖新文件。
        File.WriteAllText(State, JsonUtility.ToJson(new Journal { names = names }));
        RegisterRecovery();
        try
        {
            foreach (string name in names) Move(name, Root, Swap);
            Debug.Log($"[TileSkinBuild] {target} 临时移出 {names.Length} 个目录");
        }
        catch
        {
            Restore();
            throw;
        }
    }

    static void Move(string name, string from, string to)
    {
        if (!(CustomTilePack.ValidId(name) || name == Android || name == TileSkinPacks.Theme ||
              name == ".skin-backups")) throw new BuildFailedException("无效的隔离条目：" + name);
        string src = Path.Combine(from, name), dest = Path.Combine(to, name);
        if (Directory.Exists(src))
        {
            NoLink(src);
            if (Directory.Exists(dest) || File.Exists(dest))
                throw new BuildFailedException("恢复目标已存在，保留两份数据：" + dest);
            Directory.Move(src, dest);
        }
        if (File.Exists(src + ".meta"))
        {
            NoLink(src + ".meta");
            File.Move(src + ".meta", dest + ".meta");
        }
    }

    internal static void Restore()
    {
        if (!File.Exists(State)) return;
        NoLink(Swap);
        NoLink(State);
        NoLink(Root);
        var journal = JsonUtility.FromJson<Journal>(File.ReadAllText(State));
        foreach (string name in journal.names.Reverse()) Move(name, Swap, Root);
        File.Delete(State);
        Debug.Log("[TileSkinBuild] 已恢复隔离的皮肤包");
    }
}
#endif
