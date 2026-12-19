using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

// Run from Assets/Editor in a zhou-master test checkout, with the Windows ZIP unpacked into Jt83Test.
public static class Jt83Check
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException();
        const string folder = "Jt83Test";
        var root = new GameObject("JT83 test grid");
        try
        {
            CustomTileSkins.ScanForBatchCheck(folder);
            var ids = CustomTileSkins.Entries.Select(e => e.id).Where(id => id.StartsWith("custom/jt83/")).ToArray();
            Check(ids.Length == 20, "Wrong skin count");
            string dual = null;
            int doubles = 0;
            foreach (var id in ids)
            {
                var go = CustomTileSkins.Create(id);
                Check(go, id);
                CustomTilePack.Validate(go);
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                var mats = go.GetComponent<MeshRenderer>().sharedMaterials;
                Check(mats.All(m => m.shader.name == "Standard" && m.mainTexture && m.mainTexture.width >= 128),
                    id + " shader/texture");
                Check(Mathf.Abs(mesh.bounds.max.y) < .0001f && Mathf.Abs(mesh.bounds.size.x - 1) < .0001f &&
                    Mathf.Abs(mesh.bounds.size.z - 1) < .0001f, id + " bounds");
                if (id.Contains("/high_")) Check(Mathf.Abs(mesh.bounds.size.y - .4f) < .0001f, id + " height");
                if (mats.Length == 2)
                {
                    dual = id;
                    doubles++;
                    Check(mats.Any(m => m.IsKeywordEnabled("_ALPHATEST_ON")), id + " cutout");
                }
                Object.DestroyImmediate(go);
            }
            Check(doubles == 2, "Lost submesh");
            var grid = root.AddComponent<MapGrid>();
            grid.go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            grid.go.transform.SetParent(root.transform, false);
            SkinPainter.Paint(grid, CustomTileSkins.Template(dual), null, true, true,
                Vector3.zero, Vector3.zero, Vector3.one, SkinAnchor.TileSurface, false, false);
            var data = grid.GetComponent<GridSkinData>();
            var map = new MapInfo { GridInfos = new[,] { { new GridInfo() } } };
            GridSkinData.SyncSkinsToGridInfos(map.GridInfos, new[] { grid });
            string json = JsonHelper.ToJson(map);
            var cell = JsonHelper.FromJson<MapInfo>(json).GridInfos[0, 0];
            Check(cell.Skin.SkinId == dual && string.IsNullOrEmpty(cell.Skin.SkinGuid), "Saved ID");
            foreach (var child in data.GetSkinChildren()) Object.DestroyImmediate(child);
            CustomTileSkins.ResetSession();
            data.Data = cell.Skin;
            if (cell.SkinExtras != null) data.ExtraSkins.AddRange(cell.SkinExtras);
            data.RestoreSkinLayers();
            Check(grid.go.GetComponent<Renderer>().enabled && SkinResourcePreloader.Count(map) == 0, "Missing pack");
            GridSkinData.SyncSkinsToGridInfos(map.GridInfos, new[] { grid });
            Check(JsonHelper.ToJson(map) == json, "Missing-pack resave");
            foreach (var child in data.GetSkinChildren()) Object.DestroyImmediate(child);
            CustomTileSkins.ScanForBatchCheck(folder);
            data.RestoreSkinLayers();
            var restored = data.GetSkinChildAt(0).GetComponent<MeshRenderer>();
            Check(!grid.go.GetComponent<Renderer>().enabled && restored.sharedMaterials.Length == 2 &&
                  restored.sharedMaterials.All(m => m.mainTexture && m.shader.name == "Standard"), "Reinstall");
            Debug.Log("[TileSkinJT83] PASS models=20 dual=2 Standard, save, missing, resave, reinstall");
        }
        finally
        {
            Object.DestroyImmediate(root);
            CustomTileSkins.ResetSession();
        }
    }
}

