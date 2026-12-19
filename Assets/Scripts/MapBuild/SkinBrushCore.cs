using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 皮肤笔刷的**运行时安全**核心操作（不依赖 UnityEditor / Undo / AssetDatabase）。
/// 用途：
///   1) 编辑器自检 <see cref="CustomTileCheck"/> —— 原先调用的是编辑器版 <c>SkinPainter</c>（已随编辑器笔刷窗口一起删除）；
///   2) 需要"无 UI、无 Undo"直接换皮的维护脚本 / 批量测试。
/// 运行时笔刷面板（SkinBrushRuntime）自己还有一套带撤销栈与状态文案的实现；
/// 两者语义保持一致（同款跳过、叠层不改白膜显隐、锚点/自动贴合走 GridSkinData 同一套方法）。
/// 注意：本类只做增删改，不落盘；保存由 MapInfo 同步与地图编辑器负责。
/// </summary>
public static class SkinBrushCore
{
    // ================= 实例化 / 信息 =================

    /// <summary>实例化笔刷模型：自定义皮肤包用内存模板直接克隆；普通 prefab 按地址实例化</summary>
    /// <summary>销毁：运行中走 Destroy，编辑/批处理模式走 DestroyImmediate（自检与维护脚本会用到）</summary>
    static void Kill(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
    }

    static GameObject InstantiateSkin(Transform parent, GameObject brushAsset, GameObject sceneTemplate)
    {
        var src = brushAsset != null ? brushAsset : sceneTemplate;
        return src != null ? Object.Instantiate(src, parent, false) : null;
    }

    /// <summary>按笔刷模型构建 SkinInfo（地址/名称取皮肤目录；基准变换取实例的初始局部变换）</summary>
    static SkinInfo BuildInfo(GameObject brushAsset, GameObject sceneTemplate, Transform instance,
        Vector3 offset, Vector3 rotation, Vector3 scale, bool tileHidden, SkinAnchor anchor, bool autoFit, bool autoFitXZ)
    {
        var custom = brushAsset != null ? CustomTileSkins.FromTemplate(brushAsset) : null;
        var entry = custom ?? (brushAsset != null ? TileSkinCatalog.Current.Find(brushAsset.name) : null);
        var info = new SkinInfo
        {
            SkinGuid = custom != null ? "" : (entry != null ? entry.guid : ""),
            SkinAddress = custom != null ? custom.address : (entry != null ? entry.address : null),
            SkinName = brushAsset != null ? brushAsset.name : (sceneTemplate != null ? sceneTemplate.name : ""),
            Offset = offset,
            Rotation = rotation,
            Scale = scale,
            TileHidden = tileHidden,
            Anchor = anchor,
            AutoFit = autoFit,
            AutoFitXZ = autoFitXZ,
        };
        // 记录模型自带的局部变换作为基准：应用时 = 基准 + 用户增量（不套白膜缩放）
        if (brushAsset != null) TileSkinCatalog.Current.Bind(info);
        info.CaptureBaseTransform(instance);
        return info;
    }

    // ================= 绘制（替换主皮肤） =================

    /// <summary>整格换成 brushAsset（清掉全部叠加层）。hideOriginal=true 表示隐藏白膜（不保留白模的普通替换）</summary>
    public static void Paint(MapGrid grid, GameObject brushAsset, GameObject sceneTemplate,
        bool stripColliders, bool hideOriginal,
        Vector3 offset, Vector3 rotation, Vector3 scale, SkinAnchor anchor, bool autoFit, bool autoFitXZ)
    {
        if (grid == null) return;
        var root = grid.transform;
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) data = grid.gameObject.AddComponent<GridSkinData>();

        // 1) 清掉旧皮肤（含叠加层）
        foreach (var old in data.GetSkinChildren()) GridSkinData.DestroySkinInstance(old);
        data.ExtraSkins.Clear();

        // 2) 白膜显隐按开关设置
        data.Data.TileHidden = hideOriginal;
        if (hideOriginal) data.HideTileRenderers(); else data.ShowTileRenderers();

        // 3) 实例化新皮肤为白膜子物体
        var skin = InstantiateSkin(root, brushAsset, sceneTemplate);
        if (skin == null) return;
        if (stripColliders)
            foreach (var c in skin.GetComponentsInChildren<Collider>(true)) Kill(c);

        // 4) 写入数据（先抓基准变换，再摆位置）
        data.Data = BuildInfo(brushAsset, sceneTemplate, skin.transform,
            offset, rotation, scale, hideOriginal, anchor, autoFit, autoFitXZ);
        skin.name = GridSkinData.SkinChildName;
        skin.transform.SetSiblingIndex(Mathf.Min(1, root.childCount - 1));
        data.ApplySkinTransform();
        // Y 贴合与 XZ 水平纠错任一开启都要重算（RecomputeAutoFit 内部按各自 flag 执行）
        if (autoFit || autoFitXZ) data.RecomputeAutoFit(0);
    }

    // ================= 组合（叠加新层） =================

    /// <summary>在该格叠加一层皮肤（无主皮肤时退化为普通换皮）。叠加层不动白膜显隐</summary>
    public static void CombinePaint(MapGrid grid, GameObject brushAsset, GameObject sceneTemplate,
        bool stripColliders, bool hideOriginal,
        Vector3 offset, Vector3 rotation, Vector3 scale, SkinAnchor anchor, bool autoFit, bool autoFitXZ)
    {
        if (grid == null) return;
        var data = grid.GetComponent<GridSkinData>();
        if (data == null || data.GetSkinChild() == null)
        {
            Paint(grid, brushAsset, sceneTemplate, stripColliders, hideOriginal, offset, rotation, scale, anchor, autoFit, autoFitXZ);
            return;
        }

        // 数据层与实际子物体脱节时先自愈，再复位全部已有层（防坐标漂移）
        if (NeedsReconcile(data)) Reconcile(data);
        var existing = data.GetSkinChildren();
        for (int i = 0; i < existing.Count; i++) data.ApplySkinTransformAt(i);

        int layer = existing.Count; // 新层落在兄弟顺序末尾
        var skin = InstantiateSkin(grid.transform, brushAsset, sceneTemplate);
        if (skin == null) return;
        if (stripColliders)
            foreach (var c in skin.GetComponentsInChildren<Collider>(true)) Kill(c);

        var info = BuildInfo(brushAsset, sceneTemplate, skin.transform,
            offset, rotation, scale, false, anchor, autoFit, autoFitXZ);
        data.ExtraSkins.Add(info);
        data.ConfigureExtra(skin, layer);      // 命名 / 置顶 / sortingOrder
        data.ApplySkinTransformAt(layer);
        if (autoFit || autoFitXZ) data.RecomputeAutoFit(layer);
    }

    /// <summary>数据层条数与实际皮肤子物体是否脱节</summary>
    public static bool NeedsReconcile(GridSkinData data)
    {
        return data != null && data.ExtraSkins.Count != Mathf.Max(0, data.GetSkinChildren().Count - 1);
    }

    /// <summary>
    /// 把 ExtraSkins 重建为与实际皮肤子物体一一对应（缺数据的层按其当前变换反推基准，用户增量归零，
    /// 之后应用变换恢复出的就是当前外观）。运行时版不依赖 PrefabUtility，只用 SkinInfo 自身字段。
    /// </summary>
    public static void Reconcile(GridSkinData data)
    {
        if (data == null) return;
        var children = data.GetSkinChildren();
        var list = new List<SkinInfo>();
        for (int i = 1; i < children.Count; i++)
        {
            var child = children[i];
            var info = i - 1 < data.ExtraSkins.Count ? data.ExtraSkins[i - 1] : null;
            if (info == null || string.IsNullOrEmpty(info.SkinName))
            {
                info = new SkinInfo
                {
                    Anchor = data.Data != null ? data.Data.Anchor : SkinAnchor.TileSurface,
                    SkinName = child.name,
                };
                var t = child.transform;
                info.BaseLocalPos = t.localPosition - data.ResolveAnchorLocal(info);
                info.BaseRotation = t.localEulerAngles;
                info.BaseScale = t.localScale;
                info.BaseCaptured = true;
                info.Offset = Vector3.zero;
                info.Rotation = Vector3.zero;
                info.Scale = Vector3.one;
            }
            list.Add(info);
        }
        data.ExtraSkins = list;
    }

    // ================= 清除 =================

    /// <summary>清空该格全部皮肤（主 + 叠加层），按记账恢复白膜，并移除数据组件</summary>
    public static void Clear(MapGrid grid)
    {
        var data = grid != null ? grid.GetComponent<GridSkinData>() : null;
        if (data == null) return;
        foreach (var skin in data.GetSkinChildren()) GridSkinData.DestroySkinInstance(skin);
        if (data.Data != null && data.Data.TileHidden) data.ShowTileRenderers();
        Kill(data);
    }

    /// <summary>清空当前地图全部格子的皮肤</summary>
    public static int ClearAll()
    {
        var mm = MapManager.Instance;
        var grids = mm != null
            ? mm.GetComponentsInChildren<MapGrid>(true)
            : Object.FindObjectsOfType<MapGrid>();
        int count = 0;
        foreach (var g in grids)
        {
            if (g == null || g.GetComponent<GridSkinData>() == null) continue;
            Clear(g);
            count++;
        }
        return count;
    }

    // ================= 匹配（拖动去重用） =================

    /// <summary>该格主皮肤已是当前笔刷同款且白膜显隐一致（拖动时跳过，避免反复重建）</summary>
    public static bool HasSameSkin(MapGrid grid, GameObject brushAsset, bool hideOriginal)
    {
        if (brushAsset == null || grid == null) return false;
        var data = grid.GetComponent<GridSkinData>();
        if (data == null || data.GetSkinChild() == null) return false;
        if (data.Data.TileHidden != hideOriginal) return false;
        return IsSameBrush(data.Data, brushAsset);
    }

    /// <summary>该格任意一层皮肤已是当前笔刷同款（叠加模式拖动时跳过，避免重复叠加）</summary>
    public static bool HasAnySkinLayer(MapGrid grid, GameObject brushAsset)
    {
        if (brushAsset == null || grid == null) return false;
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) return false;
        if (data.Data != null && IsSameBrush(data.Data, brushAsset)) return true;
        foreach (var ex in data.ExtraSkins)
            if (ex != null && IsSameBrush(ex, brushAsset)) return true;
        return false;
    }

    /// <summary>皮肤数据是否来自该笔刷模型：自定义按 id 比，内置/外链按地址比，最后回退同名</summary>
    static bool IsSameBrush(SkinInfo info, GameObject brushAsset)
    {
        if (info == null) return false;
        var custom = CustomTileSkins.FromTemplate(brushAsset);
        if (custom != null) return info.SkinId == custom.id;
        var entry = TileSkinCatalog.Current.Find(brushAsset.name);
        if (entry != null && !string.IsNullOrEmpty(info.SkinAddress)) return info.SkinAddress == entry.address;
        return info.SkinName == brushAsset.name;
    }
}
