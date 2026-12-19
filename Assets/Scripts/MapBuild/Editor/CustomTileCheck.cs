using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

// 独立 Unity 进程执行，测试目录应包含 jade/ground.obj、ground.png 和 copper/pack.json、bundle。
public static class CustomTileCheck
{
    const string Jade = "custom/jade/ground", Copper = "custom/copper/ground";

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("仅限批处理");
        var folder = Environment.GetEnvironmentVariable("CUSTOM_TILE_TEST") ?? "CustomTest";
        var root = new GameObject("TestGrid");
        try
        {
            var grid = root.AddComponent<MapGrid>();
            grid.go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            grid.go.transform.SetParent(root.transform, false);
            CustomTileSkins.ScanForBatchCheck(folder);
            CustomTileSkins.ScanForBatchCheck(folder);
            var a = CustomTileSkins.Template(Jade);
            var b = CustomTileSkins.Template(Copper);
            Check(a && b && a != b && a.GetComponent<MeshFilter>().sharedMesh.triangles.Length == 36 &&
                  a.GetComponent<MeshRenderer>().sharedMaterial.mainTexture.width == 128 &&
                  b.GetComponentsInChildren<MeshRenderer>().Length == 2, "示例模型或贴图加载失败");
            SkinBrushCore.Paint(grid, a, null, true, true, Vector3.up, Vector3.zero, Vector3.one,
                SkinAnchor.TileSurface, false, false);
            SkinBrushCore.CombinePaint(grid, b, null, true, true, Vector3.right, Vector3.zero, Vector3.one,
                SkinAnchor.TileSurface, false, false);
            var data = grid.GetComponent<GridSkinData>();
            Check(SkinBrushCore.HasSameSkin(grid, a, true) && SkinBrushCore.HasAnySkinLayer(grid, b), "笔刷匹配失败");
            var map = new MapInfo { GridInfos = new[,] { { new GridInfo() } } };
            GridSkinData.SyncSkinsToGridInfos(map.GridInfos, new[] { grid });
            string json = JsonHelper.ToJson(map);
            var cell = JsonHelper.FromJson<MapInfo>(json).GridInfos[0, 0];
            Check(cell.Skin.SkinId == Jade && cell.SkinExtras[0].SkinId == Copper &&
                  cell.SkinExtras[0].MaterialSlots.Count == 2 && string.IsNullOrEmpty(cell.Skin.SkinGuid),
                "地址或材质槽异常");
            foreach (var child in data.GetSkinChildren()) Object.DestroyImmediate(child);
            CustomTileSkins.ResetSession();
            data.Data = cell.Skin;
            data.ExtraSkins = cell.SkinExtras;
            data.RestoreSkinLayers();
            Check(grid.go.GetComponent<Renderer>().enabled && data.SkinLayerCount == 2 &&
                  SkinResourcePreloader.Count(map) == 0, "缺包回退失败");
            GridSkinData.SyncSkinsToGridInfos(map.GridInfos, new[] { grid });
            Check(JsonHelper.ToJson(map) == json, "缺包保存发生变化");
            foreach (var child in data.GetSkinChildren()) Object.DestroyImmediate(child);
            CustomTileSkins.ScanForBatchCheck(folder);
            data.RestoreSkinLayers();
            Check(!grid.go.GetComponent<Renderer>().enabled && SkinResourcePreloader.Count(map) == 2 &&
                data.GetSkinChildAt(0).GetComponent<MeshRenderer>() &&
                data.GetSkinChildAt(1).GetComponentsInChildren<MeshRenderer>().Length == 2 &&
                !GridSkinData.BuildLoadKeys(data.Data).Any(), "安装后还原失败");
            Debug.Log("[TileSkinCustom] PASS obj+bundle brush=2 missing=2 restored=2");
        }
        finally
        {
            Object.DestroyImmediate(root);
            CustomTileSkins.ResetSession();
        }
    }
}
