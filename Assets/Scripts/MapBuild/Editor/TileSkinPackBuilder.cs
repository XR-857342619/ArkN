using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>只构建花海及其依赖，不触碰主程序 Addressables 输出。</summary>
public static class TileSkinPackBuilder
{
    [MenuItem("Tools/地图换皮/导出花海扩展包（当前平台）")]
    public static void Export()
    {
        var target = EditorUserBuildSettings.activeBuildTarget;
        if (target != BuildTarget.StandaloneWindows64 && target != BuildTarget.Android)
            throw new NotSupportedException("请切换到 Windows x64 或 Android");
        TileSkinCatalog.Invalidate();
        TileSkinPacking.Validate();
        var entries = TileSkinPacks.Entries();
        if (entries.Length == 0 || entries.Any(e => AssetDatabase.AssetPathToGUID(e.path) != e.guid))
            throw new InvalidDataException("花海索引缺失或过期");

        string stage = Path.GetFullPath("Library/TileSkinPacks/" + target);
        Directory.CreateDirectory(stage);
        var build = new AssetBundleBuild
        {
            assetBundleName = TileSkinPacks.Bundle,
            assetNames = entries.Select(e => e.path).ToArray(),
            addressableNames = entries.Select(e => e.id).ToArray()
        };
        var result = BuildPipeline.BuildAssetBundles(stage, new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, target);
        if (result == null || !result.GetAllAssetBundles().SequenceEqual(new[] { build.assetBundleName }) ||
            result.GetAllDependencies(build.assetBundleName).Length != 0)
            throw new InvalidDataException("花海包构建失败或仍依赖其他包");
        var bundle = Path.Combine(stage, build.assetBundleName);
        var manifest = new TileSkinPacks.Manifest
        {
            version = TileSkinPacks.Format, theme = TileSkinPacks.Theme, platform = target.ToString(),
            unity = Application.unityVersion, ids = build.addressableNames, sha256 = TileSkinPacks.Digest(bundle)
        };
        var json = Path.Combine(stage, TileSkinPacks.ManifestName);
        File.WriteAllText(json, JsonUtility.ToJson(manifest, true));
        string output = Path.GetFullPath($"Release/TileSkinPacks/{target}");
        Directory.CreateDirectory(output);
        string zip = Path.Combine(output, $"Flowersea-{target}-{manifest.sha256.Substring(0, 12)}.zip");
        var temp = zip + ".tmp";
        using (var stream = File.Create(temp))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var file in new[] { json, bundle })
            {
                var entry = archive.CreateEntry(TileSkinPacks.Theme + "/" + Path.GetFileName(file), System.IO.Compression.CompressionLevel.Fastest);
                using (var source = File.OpenRead(file))
                using (var destination = entry.Open()) source.CopyTo(destination);
            }
        }
        if (File.Exists(zip)) File.Replace(temp, zip, null);
        else File.Move(temp, zip);
        Debug.Log($"[TileSkinPacks] PASS {target}  skins={entries.Length}  bytes={new FileInfo(zip).Length}  {zip}");
    }
}
