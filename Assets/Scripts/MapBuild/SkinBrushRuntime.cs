using System;
using System.Collections.Generic;
using System.Linq;
using FairyGUI;
using MapBuilderUI;
using Lab = MapBuilderUI.MapEditorStyle;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// 皮肤笔刷·运行时版（**唯一**的换皮入口，编辑器版笔刷窗口已删除）：
/// 把换皮工具完整整合进游戏内造图界面（MapBuilderUI）。
///
/// 布局（左右面板独立悬浮，可分别收起）：
///   · 左侧（与状态栏等宽）：上=选中皮肤的预览（RenderTexture 实时渲染），下=可用皮肤列表
///     —— 列表不分内置/外部包，按"前缀名"（displayName 最后一个「·」之前的部分）
///     自动分组折叠成主题包；分不出组（或组里只有 1 个）的直接列在顶层。
///   · 右侧（340）：3 个独立子页面
///     1) 快速：4 类基础地块（地面/高台 × 可部署/不可部署）一键替换 + XYZ 三轴 90° 旋转快捷键；
///     2) 精确：选格检查或连续刷替换/组合/删除/重置 + 位置偏移/旋转/缩放自定义；
///     3) 其他：撤销、特殊替换、场景模板、目录刷新、同步 MapInfo、清除全图、诊断。
///   · 底部状态栏（右侧面板下沿）+ 「场景操作」总开关。
///
/// 运行时撤销栈最多 50 步（替换/组合/删除/清格/微调/整批换装均可撤销）。
/// 安装：UI_MapBuilder.Init() 末尾调用 SkinBrushRuntime.Install(this)。
/// </summary>
public class SkinBrushRuntime : MonoBehaviour
{
    public static SkinBrushRuntime Instance;

    /// <summary>默认皮肤目录（与皮肤包安装目录一致）</summary>
    const string DefaultFolder = "Assets/Bundles/CustomizationModel";

    // ---- 布局常量 ----
    const float Heading = 42f;
    const float LeftW = 328f, RightW = 340f;
    const float ListWidth = LeftW - 16f;
    const float ScrollbarWidth = 10f, ScrollbarGap = 6f;
    const float PreviewTitleH = 33f, PreviewImg = 192f;
    const float PreviewBoxH = PreviewTitleH + PreviewImg + 6f;
    const float ListHeaderH = 34f;
    const float TabH = 32f;
    const float StatusH = 80f;
    const float ItemH = 34f;

    // ---- 面板引用 ----
    UI_MapBuilder view;
    GComponent panel, leftPanel, rightPanel;
    GComponent previewBox, listBox, listComp, listContent, sbTrack;
    GGraph sbThumb, leftBg, rightBg, listBg;
    GLoader previewLoader;
    GTextField previewTitle, listTitle, statusText, brushLabel, targetLabel, layerLabel, templateLabel, rotLabel;
    readonly GComponent[] pageBtns = new GComponent[3];
    readonly GComponent[] pages = new GComponent[3];
    GComponent hideBtn, stripBtn, anchorBtn, autoFitBtn, autoFitXZBtn, brushOnBtn, specBtn, pickTemplateBtn;
    readonly GComponent[] quickTypeBtns = new GComponent[4];
    readonly GComponent[] rotBtns = new GComponent[6]; // X- X+ Y- Y+ Z- Z+
    GTextInput inFolder;
    GTextInput inOffX, inOffY, inOffZ, inRotX, inRotY, inRotZ, inSclX, inSclY, inSclZ;

    static readonly string[] PageNames = { "快速", "精确", "其他" };
    static readonly string[] BasicLabels = { "地面 · 可部署", "地面 · 不可部署", "高台 · 可部署", "高台 · 不可部署" };
    static readonly string[] RotNames = { "X-90", "X+90", "Y-90", "Y+90", "Z-90", "Z+90" };

    // ---- 笔刷状态 ----
    int page;                   // 0=快速 1=精确 2=其他
    int mode = -1;              // -1=停用 0=快速替换 2=特殊替换选目标 3=精确工具
    bool brushOn = true;        // 场景操作总开关（关掉后不拦截鼠标）
    bool specialReplace;        // 其他页：特殊替换点选开关
    bool hideOriginal = true;   // 精确/其他替换是否隐藏白膜（快速模式恒为隐藏）
    bool stripColliders = true;
    /// <summary>新画笔的锚点语义。默认 TileSurface：皮肤站在格子表面，预设全 0 即正确（见 SkinAnchor）。</summary>
    SkinAnchor brushAnchor = SkinAnchor.TileSurface;
    bool autoFit = true;
    bool autoFitXZ = true;
    bool pickSceneTemplate;     // 下一次场景点击 = 取场景模板笔刷
    GameObject sceneTemplate;   // 场景模板笔刷（无资源地址，战斗内不可还原）
    GameObject replaceTarget;   // 特殊替换选中的目标
    MapGrid selectedGrid;       // 精确模式选中的格子
    int selectedLayer;
    enum PreciseTool { Select, Replace, Combine, Delete, Clear }
    static readonly string[] ToolNames = { "选格", "替换", "组合", "删除", "重置" };
    readonly GComponent[] toolButtons = new GComponent[ToolNames.Length];
    PreciseTool preciseTool;
    bool ContinuousBrush => mode == 0 || (mode == 3 && preciseTool != PreciseTool.Select);
    GComponent footer, foldLeft, foldRight, collapsedToggle, selection;
    GTextField coordinate;
    GGraph leftShadow, rightShadow, statusBg;
    readonly List<string> prefabAddrs = new List<string>();
    string folder = DefaultFolder;
    int brushIndex;
    readonly HashSet<MapGrid> strokeGrids = new HashSet<MapGrid>();

    // ---- 列表（分组折叠） ----
    float listScroll;
    float listViewH = 190f;
    bool listDragging;
    float listLastY;
    bool sbDragging;
    float sbDragStartY;
    float sbDragStartThumbY;
    const float MinThumbHeight = 34f;
    readonly List<GComponent> listRows = new List<GComponent>();
    readonly List<int> rowItems = new List<int>();      // 每行对应的 prefabAddrs 下标（-1 = 分组头）
    readonly List<string> rowGroups = new List<string>(); // 分组头行对应的分组名
    /// <summary>当前**展开**的分组名。默认空 = 全部分组折叠（新装/新导出的包先看目录，不铺满列表）</summary>
    readonly HashSet<string> expanded = new HashSet<string>();
    string[] groupKeys;                                  // 与 prefabAddrs 同长：分组名 or null

    // ---- 预览 ----
    RenderTexture previewRT;
    GameObject previewRig;
    GameObject previewInstance;
    const float PreviewPos = 5000f;
    const int PreviewLayer = 21;
    const int PreviewRT = 512;

    // ---- 撤销栈 ----
    class GridSnapshot
    {
        public MapGrid grid;
        public bool hadComponent;
        public SkinInfo data;
        public List<SkinInfo> extras;
    }
    readonly List<List<GridSnapshot>> undoStack = new List<List<GridSnapshot>>();
    List<GridSnapshot> strokeBatch;

    // ================= 安装 =================

    public static void Install(UI_MapBuilder mapView)
    {
        if (!FeatureFlags.SkinBrush || (Instance != null && Instance.view == mapView)) return;
        if (Instance != null) Destroy(Instance.gameObject);
        var go = new GameObject("SkinBrushRuntime");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<SkinBrushRuntime>();
        Instance.view = mapView;
        Instance.BuildPanel();
    }

    internal void ResetMap()
    {
        EndStrokeBatch();
        undoStack.Clear();
        strokeGrids.Clear();
        selectedGrid = null;
        selectedLayer = 0;
        sceneTemplate = replaceTarget = null;
        pickSceneTemplate = specialReplace = false;
        brushOn = true;
        preciseTool = PreciseTool.Select;
        leftPanel.visible = rightPanel.visible = true;
        RefreshTools();
        targetLabel.text = "（未选中）";
        templateLabel.text = "（无）";
        UpdateLayerLabel();
        SelectPage(0);
    }

    internal void ApplySceneInput(bool down)
    {
        if (!brushOn || (mode < 0 && !pickSceneTemplate)) return;
        if (down)
        {
            EndStrokeBatch();
            strokeGrids.Clear();
            if (ContinuousBrush) strokeBatch = new List<GridSnapshot>();
        }
        if (down || (ContinuousBrush && strokeBatch != null)) PickAndApply();
    }

    void PickAndApply()
    {
        var cam = Camera.main;
        if (cam == null) return;
        RaycastHit hit;
        if (!Physics.Raycast(cam.ScreenPointToRay(Input.mousePosition), out hit, 100f, 1 << 0)) return;
        var hitGo = hit.collider != null ? hit.collider.gameObject : null;
        if (hitGo == null) return;

        // 取场景模板笔刷：下一次场景点击优先级最高
        if (pickSceneTemplate)
        {
            pickSceneTemplate = false;
            RefreshToggleVisual();
            sceneTemplate = hitGo;
            if (templateLabel != null) templateLabel.text = Ellipsize(hitGo.name, 16);
            SetStatus($"已取场景物体为笔刷模板：{hitGo.name}\n（模板无资源地址，战斗内按存档重建时无法还原）");
            return;
        }

        var grid = hitGo.GetComponentInParent<MapGrid>();
        try
        {
            switch (mode)
            {
                case 0: // 快速：拖动刷（普通替换，隐藏白模）
                    if (grid == null) return;
                    if (!strokeGrids.Add(grid)) return;
                    DoReplace(grid, true);
                    break;
                case 2: // 特殊替换：选中场景物体（格子本体受保护）
                    if (grid != null) { SetStatus("格子本体/白膜不可特殊替换（机制载体）\n请点场景里的装饰物等自由物体"); return; }
                    replaceTarget = hitGo;
                    if (targetLabel != null) targetLabel.text = Ellipsize(hitGo.name, 14);
                    SetStatus($"已选中目标：{hitGo.name}\n点「替换为笔刷」执行；点「取为笔刷」把它设为模板");
                    break;
                case 3:
                    if (grid == null || !strokeGrids.Add(grid)) return;
                    ApplyPreciseTool(grid);
                    break;
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[SkinBrushRT] {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            SetStatus("出错：" + e.Message);
        }
    }

    // ================= 基础地块类型 =================

    static int BasicType(MapGrid grid)
    {
        return (grid.FarAttackGrid ? 2 : 0) + (grid.CanBuildUnit ? 0 : 1);
    }

    /// <summary>把当前选中的皮肤一键换到全图该类型地块（整格替换：隐藏白模、移除旧叠加层）</summary>
    void QuickReplaceType(int type)
    {
        var mm = MapManager.Instance;
        var map = UI_MapBuilder.Instance?.MapInfo?.GridInfos;
        if (mm == null || map == null) { SetStatus("请先加载或新建地图"); return; }
        if (CurrentAddress() == null && sceneTemplate == null) { SetStatus("请先在左侧列表选择一个皮肤"); return; }

        var grids = mm.GetComponentsInChildren<MapGrid>(true)
            .Where(g => g != null && g.X >= 0 && g.Y >= 0 && g.X < map.GetLength(0) && g.Y < map.GetLength(1)
                        && map[g.X, g.Y] != null && BasicType(g) == type).ToList();
        if (grids.Count == 0) { SetStatus($"{BasicLabels[type]}：地图上没有这类地块"); return; }

        var before = new List<GridSnapshot>();
        int done = 0;
        try
        {
            EndStrokeBatch();
            foreach (var grid in grids)
            {
                var data = grid.GetComponent<GridSkinData>();
                if (data != null && data.GetSkinChild() != null && !data.Data.HasReference())
                {   // 主层无法按地址还原（场景模板皮肤），保留不覆盖
                    continue;
                }
                before.Add(Capture(grid));
                DoReplace(grid, true, false); // 不落撤销：整批一次入栈
                done++;
            }
            if (done == 0) { SetStatus("没有可替换的格子（主层无法还原）"); return; }
            PushUndo(before);
            UpdateLayerLabel();
            SetStatus($"已把「{CurrentBrushName()}」换到 {done} 格 {BasicLabels[type]}\n（隐藏白模；点「撤销」可整批恢复）");
        }
        catch (Exception ex)
        {
            if (before.Count > 0) RestoreSnapshots(before);
            SetStatus("换装已取消：" + ex.Message);
            Debug.LogException(ex);
        }
    }

    // ================= 模式实现 =================

    /// <summary>整格换成当前笔刷（quick=true 恒隐藏白膜；pushUndo=false 时由调用方整批入栈）</summary>
    void DoReplace(MapGrid grid, bool quick = false, bool pushUndo = true)
    {
        var info = BuildCurrentBrushInfo();
        if (info == null) { SetStatus("笔刷未就绪：请先在左侧列表选择皮肤"); return; }

        bool hide = quick || hideOriginal;
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) data = grid.gameObject.AddComponent<GridSkinData>();

        // 同款同显隐：拖动时跳过（放在 PushUndo 前，避免压入无效撤销步）
        if (data.Data != null && data.Data.SkinAddress == info.SkinAddress
            && data.Data.TileHidden == hide && data.GetSkinChild() != null)
        {
            if (!quick) SetStatus($"({grid.X},{grid.Y}) 已使用该皮肤");
            return;
        }

        if (pushUndo) PushUndo(Capture(grid));

        // 清全部旧皮肤层（运行时 Destroy 延迟生效 → 先摘出层级树）
        foreach (var c in data.GetSkinChildren()) DetachAndDestroy(c);
        data.ExtraSkins.Clear();

        info.TileHidden = hide;
        data.Data = info;

        var instance = InstantiateCurrentBrush();
        if (instance != null)
        {
            instance.name = GridSkinData.SkinChildName;
            instance.transform.SetParent(grid.transform, false);
            instance.transform.SetSiblingIndex(Mathf.Min(1, grid.transform.childCount - 1));
            if (stripColliders) StripColliders(instance);
        }
        if (hide) data.HideTileRenderers(); else data.ShowTileRenderers();
        data.ApplySkinTransform();
        if (autoFit || autoFitXZ) data.RecomputeAutoFit(0);

        if (pushUndo) SetStatus($"已换皮 ({grid.X},{grid.Y})：{NameOf(info.SkinAddress ?? info.SkinName)}");
    }

    void DoCombine(MapGrid grid)
    {
        var info = BuildCurrentBrushInfo();
        if (info == null) { SetStatus("笔刷未就绪：请先在左侧列表选择皮肤"); return; }

        var data = grid.GetComponent<GridSkinData>();
        if (data == null || data.GetSkinChild() == null) { DoReplace(grid); return; }

        // 已有同款时定位到对应层，便于直接微调。
        for (int i = 0; i <= data.ExtraSkins.Count; i++)
        {
            var layerInfo = data.GetSkinInfoAt(i);
            if (layerInfo == null || layerInfo.SkinAddress != info.SkinAddress) continue;
            selectedLayer = i;
            SetStatus($"({grid.X},{grid.Y}) 第 {i + 1} 层已使用该皮肤");
            return;
        }

        PushUndo(Capture(grid));

        int layer = data.ExtraSkins.Count;
        info.TileHidden = false; // 叠加层不动白膜显隐
        data.ExtraSkins.Add(info);

        var instance = InstantiateCurrentBrush();
        if (instance != null)
        {
            if (stripColliders) StripColliders(instance);
            data.ConfigureExtra(instance, layer + 1);
            data.ApplySkinTransformAt(layer + 1);
            if (autoFit || autoFitXZ) data.RecomputeAutoFit(layer + 1);
        }
        selectedLayer = layer + 1;
        SetStatus($"已叠加 ({grid.X},{grid.Y}) 第 {data.ExtraSkins.Count + 1} 层：{NameOf(info.SkinAddress ?? info.SkinName)}");
    }

    void DoDelete(MapGrid grid)
    {
        var data = grid.GetComponent<GridSkinData>();
        var children = data?.GetSkinChildren();
        if (children == null || children.Count == 0)
        { SetStatus($"({grid.X},{grid.Y}) 无皮肤"); return; }

        if (children.Count > 1)
        {
            PushUndo(Capture(grid));
            DetachAndDestroy(children[children.Count - 1]);
            data.ExtraSkins.RemoveAt(data.ExtraSkins.Count - 1);
            selectedLayer = children.Count - 2;
            SetStatus($"已删除 ({grid.X},{grid.Y}) 最上层皮肤");
        }
        else
        {
            DoClear(grid, $"已清除 ({grid.X},{grid.Y}) 整格皮肤");
        }
    }

    /// <summary>清整格：销毁全部皮肤层、按记账恢复白膜、移除数据组件</summary>
    void DoClear(MapGrid grid, string okMsg)
    {
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) { SetStatus($"({grid.X},{grid.Y}) 无皮肤"); return; }

        PushUndo(Capture(grid));
        foreach (var c in data.GetSkinChildren()) DetachAndDestroy(c);
        if (data.Data != null && data.Data.TileHidden) data.ShowTileRenderers();
        Destroy(data);
        SetStatus(okMsg);
    }

    void DoClearAll()
    {
        var mm = MapManager.Instance;
        var grids = mm != null
            ? mm.GetComponentsInChildren<MapGrid>(true)
            : FindObjectsOfType<MapGrid>();

        var snaps = new List<GridSnapshot>();
        foreach (var g in grids)
        {
            if (g == null || g.GetComponent<GridSkinData>() == null) continue;
            snaps.Add(Capture(g));
            var d = g.GetComponent<GridSkinData>();
            foreach (var c in d.GetSkinChildren()) DetachAndDestroy(c);
            if (d.Data != null && d.Data.TileHidden) d.ShowTileRenderers();
            Destroy(d);
        }
        if (snaps.Count == 0) { SetStatus("全图没有皮肤"); return; }
        PushUndo(snaps);
        UpdateLayerLabel();
        SetStatus($"已清除全图 {snaps.Count} 格皮肤（可撤销）");
    }

    /// <summary>对选中格子重跑一次自动贴合（地块类型被改过时用它修正）</summary>
    void DoRefitSelected()
    {
        var grid = selectedGrid;
        if (grid == null) { SetStatus("先在「精确」页点击一个格子选中，再点重新贴合"); return; }
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) { SetStatus($"({grid.X},{grid.Y}) 没有皮肤数据"); return; }
        PushUndo(Capture(grid));
        for (int i = 0; i < data.SkinLayerCount; i++)
        {
            var info = data.GetSkinInfoAt(i);
            if (info == null) continue;
            info.AutoFit = autoFit;
            info.AutoFitXZ = autoFitXZ;
        }
        int n = data.RecomputeAutoFitAll();
        SetStatus(n > 0
            ? $"已重新贴合 ({grid.X},{grid.Y}) {n} 层（{(data.IsHighTile ? "高台：底面贴地面平面" : "地面：顶面贴地块顶面")}）"
            : $"({grid.X},{grid.Y}) 无需调整（未开自动贴合或无渲染体）");
    }

    /// <summary>诊断：把选中格子各层皮肤的锚点/基准/合成坐标/包围盒/竖直偏差打到状态栏与 Console</summary>
    void DoDiagnose()
    {
        var grid = selectedGrid;
        if (grid == null) { SetStatus("先在「精确」页点击一个格子选中，再点诊断"); return; }
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) { SetStatus($"({grid.X},{grid.Y}) 没有皮肤数据"); return; }

        var lines = new List<string>();
        lines.Add($"({grid.X},{grid.Y}) 表面世界Y={data.GetTileSurfaceWorldY():F3}  层数={data.SkinLayerCount}");
        for (int i = 0; i < data.SkinLayerCount; i++) lines.Add(data.DescribeLayer(i));
        var text = string.Join(System.Environment.NewLine, lines);
        Debug.Log("[SkinBrushRT] 皮肤诊断\n" + text);
        SetStatus(text);
    }

    static string AnchorName(SkinAnchor a)
    {
        switch (a)
        {
            case SkinAnchor.TileSurface: return "表面";
            case SkinAnchor.GridOrigin: return "格子原点";
            default: return "中心";
        }
    }

    static string AnchorHint(SkinAnchor a)
    {
        switch (a)
        {
            case SkinAnchor.TileSurface: return "皮肤原点对齐格子可视表面（白膜顶面），预设全 0 即贴合";
            case SkinAnchor.GridOrigin: return "对齐 MapGrid 原点，不含白膜偏移";
            default: return "对齐白膜几何中心（旧语义，皮肤会下沉约 0.3）";
        }
    }

    // ---- 特殊替换 ----

    void DoReplaceSceneObject()
    {
        if (replaceTarget == null) { SetStatus("先打开「特殊替换点击」并点选一个场景物体"); return; }

        GameObject instance;
        var addr = CurrentAddress();
        if (addr != null)
        {
            instance = InstantiateByAddress(addr);
            if (instance == null) { SetStatus($"皮肤加载失败：{NameOf(addr)}"); return; }
        }
        else if (sceneTemplate != null)
        {
            instance = Instantiate(sceneTemplate);
        }
        else { SetStatus("皮肤未就绪：请先在左侧列表选择皮肤"); return; }

        var old = replaceTarget;
        instance.transform.SetParent(old.transform.parent, true);
        instance.transform.localPosition = old.transform.localPosition;
        instance.transform.localRotation = old.transform.localRotation;
        instance.transform.localScale = old.transform.localScale;
        GridSkinData.DestroySkinInstance(old);
        replaceTarget = null;
        if (targetLabel != null) targetLabel.text = "（未选中）";
        SetStatus("已特殊替换（此操作不在撤销栈内）");
    }

    // ---- 精确模式：层与预设 ----

    void CycleLayer(int delta)
    {
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        if (data == null) { SetStatus("先在场景中点击一个格子选中"); return; }
        int count = data.SkinLayerCount;
        if (count == 0) { SetStatus("该格没有皮肤层"); return; }
        selectedLayer = (selectedLayer + delta + count) % count;
        UpdateLayerLabel();
    }

    void UpdateLayerLabel()
    {
        if (layerLabel == null) return;
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        int count = data != null ? data.SkinLayerCount : 0;
        selectedLayer = Mathf.Clamp(selectedLayer, 0, Mathf.Max(0, count - 1));
        if (selectedGrid == null) { layerLabel.text = "选中格：（未选中）"; return; }
        coordinate.text = $"{selectedGrid.X:00}, {selectedGrid.Y:00}";
        string layers = count == 0 ? "无皮肤" : $"第 {selectedLayer + 1}/{count} 层";
        layerLabel.text = $"选中格 ({selectedGrid.X},{selectedGrid.Y})  {layers}";
    }

    /// <summary>把预设输入框的值应用到选中层（位置/旋转偏移，缩放 0 视为 1）</summary>
    void ApplyPresetToLayer()
    {
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        if (data == null || data.SkinLayerCount == 0) { SetStatus("先选中一个已换皮的格子"); return; }
        int layer = Mathf.Clamp(selectedLayer, 0, data.SkinLayerCount - 1);
        var info = data.GetSkinInfoAt(layer);
        if (info == null) return;

        PushUndo(Capture(selectedGrid));
        info.Offset = ReadPresetOffset();
        info.Rotation = new Vector3(ReadFloat(inRotX), ReadFloat(inRotY), ReadFloat(inRotZ));
        float sx = ReadFloat(inSclX), sy = ReadFloat(inSclY), sz = ReadFloat(inSclZ);
        info.Scale = new Vector3(sx == 0 ? 1 : sx, sy == 0 ? 1 : sy, sz == 0 ? 1 : sz);
        data.ApplySkinTransformAt(layer);
        SetStatus($"已微调 ({selectedGrid.X},{selectedGrid.Y}) 第 {layer + 1} 层（可撤销）");
    }

    /// <summary>读选中层的偏移/旋转/缩放到预设输入框</summary>
    void ReadLayerToPreset()
    {
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        if (data == null || data.SkinLayerCount == 0) { SetStatus("先选中一个已换皮的格子"); return; }
        int layer = Mathf.Clamp(selectedLayer, 0, data.SkinLayerCount - 1);
        var info = data.GetSkinInfoAt(layer);
        if (info == null) return;

        SetInput(inOffX, info.Offset.x); SetInput(inOffY, info.Offset.y); SetInput(inOffZ, info.Offset.z);
        SetInput(inRotX, info.Rotation.x); SetInput(inRotY, info.Rotation.y); SetInput(inRotZ, info.Rotation.z);
        var sc = info.GetScaleMultiplier();
        SetInput(inSclX, sc.x); SetInput(inSclY, sc.y); SetInput(inSclZ, sc.z);
        SetStatus($"已读取 ({selectedGrid.X},{selectedGrid.Y}) 第 {layer + 1} 层到预设");
    }

    void ResetLayer()
    {
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        if (data == null || data.SkinLayerCount == 0) { SetStatus("先选中一个已换皮的格子"); return; }
        int layer = Mathf.Clamp(selectedLayer, 0, data.SkinLayerCount - 1);
        var info = data.GetSkinInfoAt(layer);
        if (info == null) return;

        PushUndo(Capture(selectedGrid));
        info.Offset = Vector3.zero;
        info.Rotation = Vector3.zero;
        info.Scale = Vector3.zero; // 全零语义 = 1（兼容旧数据约定）
        data.ApplySkinTransformAt(layer);
        SetStatus($"已重置 ({selectedGrid.X},{selectedGrid.Y}) 第 {layer + 1} 层（可撤销）");
    }

    // ---- 快速模式：XYZ 90° 旋转快捷键 ----

    /// <summary>axis: 0=X 1=Y 2=Z；delta: ±90。改的是"预设旋转"，下一次绘制生效；也支持 ⌘ 直接作用于选中层。</summary>
    void RotatePreset(int axis, float delta)
    {
        GTextInput input = axis == 0 ? inRotX : axis == 1 ? inRotY : inRotZ;
        float v = ReadFloat(input) + delta;
        v = Mathf.Repeat(v + 180f, 360f) - 180f; // 归一到 (-180,180]
        SetInput(input, v);
        RefreshRotLabel();

        // 有选中格：把整格所有层的旋转跟着转（快捷键 = 即时生效，不用再点"应用"）
        var data = selectedGrid != null ? selectedGrid.GetComponent<GridSkinData>() : null;
        if (data != null && data.SkinLayerCount > 0)
        {
            PushUndo(Capture(selectedGrid));
            for (int i = 0; i < data.SkinLayerCount; i++)
            {
                var info = data.GetSkinInfoAt(i);
                if (info == null) continue;
                var r = info.Rotation;
                r[axis] = Mathf.Repeat(r[axis] + delta + 180f, 360f) - 180f;
                info.Rotation = r;
                data.ApplySkinTransformAt(i);
            }
            SetStatus($"已旋转 ({selectedGrid.X},{selectedGrid.Y}) 全部 {data.SkinLayerCount} 层：{RotNames[axis * 2 + (delta > 0 ? 1 : 0)]}");
            return;
        }
        SetStatus($"笔刷预设旋转：X {ReadFloat(inRotX):0}° / Y {ReadFloat(inRotY):0}° / Z {ReadFloat(inRotZ):0}°（下一次绘制生效）");
    }

    void RefreshRotLabel()
    {
        if (rotLabel == null) return;
        rotLabel.text = $"预设旋转  X {ReadFloat(inRotX):0}°   Y {ReadFloat(inRotY):0}°   Z {ReadFloat(inRotZ):0}°";
    }

    // ================= 预览 =================

    void ShowPreviewForCurrentBrush()
    {
        var addr = CurrentAddress();
        GameObject src;
        if (addr != null) src = InstantiateByAddress(addr);
        else if (sceneTemplate != null) src = Instantiate(sceneTemplate);
        else { SetStatus("没有可预览的皮肤"); return; }
        if (src == null)
        {
            SetStatus(CustomTileSkins.IsCustom(addr) ? "自定义皮肤加载失败，请检查模型、材质和包版本" : "预览失败：实例化返回空");
            return;
        }
        ShowPreview(src);
    }

    void ShowPreview(GameObject src)
    {
        EnsurePreviewRig();
        CleanupPreviewInstance();
        previewInstance = src;

        // 隔离：独立 layer + 远处摆放 + 关掉碰撞体/相机/光源/音源，绝不干扰地图渲染与射线
        StripColliders(previewInstance);
        SetLayerRecursive(previewInstance.transform, PreviewLayer);
        previewInstance.transform.position = new Vector3(PreviewPos, PreviewPos, PreviewPos);
        foreach (var a in previewInstance.GetComponentsInChildren<AudioSource>(true)) a.enabled = false;
        foreach (var c in previewInstance.GetComponentsInChildren<Camera>(true)) c.enabled = false;
        foreach (var l in previewInstance.GetComponentsInChildren<Light>(true)) l.enabled = false;

        var bounds = GetRenderBounds(previewInstance);
        var cam = previewRig.GetComponentInChildren<Camera>();
        if (bounds.extents == Vector3.zero)
        {
            if (previewTitle != null) previewTitle.text = "预览 · " + Ellipsize(CleanName(previewInstance), 14) + "（无渲染体）";
            SetStatus($"预览：{CleanName(previewInstance)}（无渲染体，纯逻辑 prefab）");
            return;
        }
        var dir = new Vector3(1f, 0.7f, -1f).normalized; // 右上前方 3/4 视角
        float dist = bounds.extents.magnitude / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.15f + 0.05f;
        cam.transform.position = bounds.center + dir * dist;
        cam.transform.LookAt(bounds.center);
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = dist * 20f + 100f;

        if (previewTitle != null) previewTitle.text = Ellipsize(CurrentBrushName(), 20);
        var slots = SkinMaterialSlot.Read(previewInstance);
        if (slots.Count > 0)
            SetStatus($"材质 {slots.Count} 槽 · {slots[0].Material} / {slots[0].Texture ?? "无主贴图"}");
    }

    void EnsurePreviewRig()
    {
        if (previewRig != null) return;
        if (previewRT == null) previewRT = new RenderTexture(PreviewRT, PreviewRT, 24);
        previewRig = new GameObject("SkinBrushPreviewRig");
        DontDestroyOnLoad(previewRig);

        var camGo = new GameObject("cam");
        camGo.transform.SetParent(previewRig.transform, false);
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = true; // 常开：每帧渲染到 RenderTexture
        cam.cullingMask = 1 << PreviewLayer;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Lab.Pale;
        cam.fieldOfView = 30;
        cam.nearClipPlane = 0.01f;
        cam.targetTexture = previewRT;

        var lightGo = new GameObject("light");
        lightGo.transform.SetParent(previewRig.transform, false);
        lightGo.transform.rotation = Quaternion.Euler(45f, 30f, 0f);
        var lit = lightGo.AddComponent<Light>();
        lit.type = LightType.Directional;
        lit.cullingMask = 1 << PreviewLayer;
        lit.intensity = 1.1f;
        lit.shadows = LightShadows.None;
    }

    static void SetLayerRecursive(Transform t, int layer)
    {
        t.gameObject.layer = layer;
        for (int i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i), layer);
    }

    /// <summary>超长文本省略：保留前 max 个字符，尾部用省略号</summary>
    static string Ellipsize(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || max <= 1 || s.Length <= max) return s;
        return s.Substring(0, max - 1) + "…";
    }

    /// <summary>实例显示名：去掉 "(Clone)" 后缀</summary>
    static string CleanName(GameObject go)
    {
        return go.name.Replace("(Clone)", "").Trim();
    }

    static Bounds GetRenderBounds(GameObject go)
    {
        var rs = go.GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) return new Bounds(Vector3.zero, Vector3.zero);
        var b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }

    void CleanupPreviewInstance()
    {
        if (previewInstance == null) return;
        DetachAndDestroy(previewInstance);
        previewInstance = null;
    }

    void OnDestroy()
    {
        CleanupPreviewInstance();
        if (previewRig != null) Destroy(previewRig.gameObject);
        if (previewRT != null) previewRT.Release();
    }

    // ================= 撤销 =================

    GridSnapshot Capture(MapGrid grid)
    {
        var s = new GridSnapshot { grid = grid, extras = new List<SkinInfo>() };
        var data = grid.GetComponent<GridSkinData>();
        if (data == null) return s;
        s.hadComponent = true;
        if (data.Data != null) s.data = data.Data.Clone();
        foreach (var ex in data.ExtraSkins)
            if (ex != null) s.extras.Add(ex.Clone());
        return s;
    }

    void PushUndo(List<GridSnapshot> snaps)
    {
        if (snaps == null || snaps.Count == 0) return;
        if (strokeBatch != null) { strokeBatch.AddRange(snaps); return; }
        undoStack.Add(snaps);
        if (undoStack.Count > 50) undoStack.RemoveAt(0);
    }

    void PushUndo(GridSnapshot s) { PushUndo(new List<GridSnapshot> { s }); }

    /// <summary>笔画结束：把本批次快照去重（同格保留最早一份 = 操作前状态）后作为一步撤销入栈</summary>
    internal void EndStrokeBatch()
    {
        var batch = strokeBatch;
        strokeBatch = null;
        if (batch == null || batch.Count == 0) return;
        var seen = new HashSet<MapGrid>();
        var merged = new List<GridSnapshot>();
        foreach (var s in batch)
            if (s.grid != null && seen.Add(s.grid)) merged.Add(s);
        if (merged.Count == 0) return;
        undoStack.Add(merged);
        if (undoStack.Count > 50) undoStack.RemoveAt(0);
    }

    void DoUndo()
    {
        if (undoStack.Count == 0) { SetStatus("没有可撤销的操作"); return; }
        var snaps = undoStack[undoStack.Count - 1];
        undoStack.RemoveAt(undoStack.Count - 1);
        RestoreSnapshots(snaps);
        UpdateLayerLabel();
        SetStatus($"已撤销（剩余 {undoStack.Count} 步）");
    }

    void RestoreSnapshots(List<GridSnapshot> snaps)
    {
        foreach (var s in snaps)
        {
            if (s.grid == null) continue;
            var data = s.grid.GetComponent<GridSkinData>();
            if (data != null)
                foreach (var c in data.GetSkinChildren()) DetachAndDestroy(c);

            if (!s.hadComponent)
            {
                if (data != null)
                {
                    data.ShowTileRenderers(); // 当时不存组件 = 白膜原本可见
                    Destroy(data);
                }
                continue;
            }

            if (data == null) data = s.grid.gameObject.AddComponent<GridSkinData>();
            data.Data = s.data != null ? s.data.Clone() : new SkinInfo();
            data.ExtraSkins = s.extras != null
                ? s.extras.Select(x => x.Clone()).ToList()
                : new List<SkinInfo>();
            if (data.ShouldHideTile) data.HideTileRenderers(); else data.ShowTileRenderers();
            if (data.Data.HasReference() || data.ExtraSkins.Count > 0)
            {
                data.ReapplyFromData();  // 按数据重建主皮肤实例
                data.ReapplyExtras();    // 补建叠加层并对位
            }
        }
    }

    // ================= 笔刷数据 =================

    /// <summary>按当前选择构建 SkinInfo（基准变换读资源根；场景模板无地址）</summary>
    SkinInfo BuildCurrentBrushInfo()
    {
        var addr = CurrentAddress();
        if (addr == null)
        {
            if (sceneTemplate == null) return null;
            var st = sceneTemplate.transform;
            return new SkinInfo
            {
                SkinName = sceneTemplate.name, // 无地址/GUID：战斗内按存档重建无法还原
                Offset = ReadPresetOffset(),
                Rotation = new Vector3(ReadFloat(inRotX), ReadFloat(inRotY), ReadFloat(inRotZ)),
                Scale = ReadPresetScale(),
                TileHidden = hideOriginal,
                Anchor = brushAnchor,
                AutoFit = autoFit,
                AutoFitXZ = autoFitXZ,
                BaseLocalPos = st.localPosition,
                BaseRotation = st.localEulerAngles,
                BaseScale = st.localScale,
                BaseCaptured = true,
            };
        }

        var prefab = LoadPrefabAsset(addr);
        if (prefab == null)
        {
            SetStatus($"皮肤资源加载失败：{addr}\n（编辑器 AssetDatabase 也未命中，路径无效？）");
            return null;
        }
        var t = prefab.transform;
        var info = new SkinInfo
        {
            SkinAddress = ToAddressKey(addr),
            SkinName = NameOf(addr),
#if UNITY_EDITOR
            // 记 GUID：战斗内重建时 GridSkinData.LoadSkinInstance 的编辑器兜底靠它
            SkinGuid = CustomTileSkins.IsCustom(addr) ? "" : UnityEditor.AssetDatabase.AssetPathToGUID(addr),
#endif
            Offset = ReadPresetOffset(),
            Rotation = new Vector3(ReadFloat(inRotX), ReadFloat(inRotY), ReadFloat(inRotZ)),
            Scale = ReadPresetScale(),
            TileHidden = hideOriginal,
            Anchor = brushAnchor,
            AutoFit = autoFit,
            AutoFitXZ = autoFitXZ,
            BaseLocalPos = t.localPosition,
            BaseRotation = t.localEulerAngles,
            BaseScale = t.localScale,
            BaseCaptured = true,
        };
        TileSkinCatalog.Current.Bind(info);
        return info;
    }

    /// <summary>按地址取 prefab 资源（读基准变换用）</summary>
    static GameObject LoadPrefabAsset(string addr)
    {
        if (CustomTileSkins.IsCustom(addr)) return CustomTileSkins.Template(addr);
#if UNITY_EDITOR
        if (addr.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && System.IO.Path.HasExtension(addr))
        {
            var p = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(addr);
            if (p != null) return p;
        }
#endif
        try { return ResHelper.GetAsset<GameObject>(addr); }
        catch { /* 无效地址 */ }
#if UNITY_EDITOR
        if (addr.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            return UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(addr);
#endif
        return null;
    }

    /// <summary>按地址实例化（编辑器内 .prefab 路径直接走 AssetDatabase）</summary>
    static GameObject InstantiateByAddress(string addr)
    {
        if (CustomTileSkins.IsCustom(addr)) return CustomTileSkins.Create(addr);
#if UNITY_EDITOR
        if (addr.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && System.IO.Path.HasExtension(addr))
        {
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(addr);
            if (prefab != null)
                return (GameObject)UnityEditor.PrefabUtility.InstantiatePrefab(prefab);
        }
#endif
        GameObject inst = null;
        try { inst = ResHelper.Instantiate(addr); } catch { /* 无效地址 */ }
#if UNITY_EDITOR
        if (inst == null && addr.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
        {
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(addr);
            if (prefab != null)
                inst = (GameObject)UnityEditor.PrefabUtility.InstantiatePrefab(prefab);
        }
#endif
        return inst;
    }

    /// <summary>按当前选择实例化（prefab 走地址；场景模板走克隆）</summary>
    GameObject InstantiateCurrentBrush()
    {
        var addr = CurrentAddress();
        if (addr != null) return InstantiateByAddress(addr);
        if (sceneTemplate != null) return Instantiate(sceneTemplate);
        return null;
    }

    /// <summary>销毁皮肤实例：先脱离父级，并负责 Addressables.ReleaseInstance</summary>
    static void DetachAndDestroy(GameObject go)
    {
        GridSkinData.DestroySkinInstance(go);
    }

    static void StripColliders(GameObject go)
    {
        foreach (var c in go.GetComponentsInChildren<Collider>(true))
            Destroy(c);
    }

    Vector3 ReadPresetOffset()
    {
        return new Vector3(ReadFloat(inOffX), ReadFloat(inOffY), ReadFloat(inOffZ));
    }

    Vector3 ReadPresetScale()
    {
        float sx = ReadFloat(inSclX), sy = ReadFloat(inSclY), sz = ReadFloat(inSclZ);
        return new Vector3(sx == 0 ? 1 : sx, sy == 0 ? 1 : sy, sz == 0 ? 1 : sz);
    }

    static float ReadFloat(GTextInput input)
    {
        if (input == null || string.IsNullOrEmpty(input.text)) return 0;
        return float.TryParse(input.text.Trim(), out var v) ? v : 0;
    }

    static void SetInput(GTextInput input, float v)
    {
        if (input != null) input.text = v.ToString("0.###");
    }

    string CurrentAddress()
    {
        return prefabAddrs.Count > 0 ? prefabAddrs[Mathf.Clamp(brushIndex, 0, prefabAddrs.Count - 1)] : null;
    }

    string CurrentBrushName()
    {
        var addr = CurrentAddress();
        if (addr != null)
            return TileSkinCatalog.Current.Find(addr)?.displayName ?? NameOf(addr);
        return sceneTemplate != null ? sceneTemplate.name : "（未选皮肤）";
    }

    /// <summary>把"编辑器资源路径"归一化成 Addressables 地址（项目约定地址 = 资产路径去扩展名）</summary>
    static string ToAddressKey(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        path = path.Replace('\\', '/');
        var ext = System.IO.Path.GetExtension(path);
        if (!string.IsNullOrEmpty(ext)) return path.Substring(0, path.Length - ext.Length);
        return path;
    }

    static string NameOf(string addr)
    {
        if (string.IsNullOrEmpty(addr)) return "";
        int i = addr.LastIndexOf('/');
        var s = i >= 0 ? addr.Substring(i + 1) : addr;
        return s.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 7) : s;
    }

    // ================= 皮肤列表（按前缀名分组折叠） =================

    /// <summary>目录输入归一化：反斜杠→正斜杠、去首尾空白与尾斜杠</summary>
    static string NormalizeFolder(string f)
    {
        f = (f ?? "").Trim().Replace('\\', '/').TrimEnd('/');
        return string.IsNullOrEmpty(f) ? DefaultFolder : f;
    }

    void RefreshPrefabs()
    {
        var prev = CurrentAddress();
        prefabAddrs.Clear();
        folder = NormalizeFolder(folder);
        CustomTileSkins.ScanDefault();
        // 目录输入仅筛选内置资源，外置包始终只从 StreamingAssets 发现。
        prefabAddrs.AddRange(CustomTileSkins.Entries.Select(e => e.address));
        int customCount = prefabAddrs.Count;
#if !UNITY_EDITOR
        int locatorCount = 0;
        string sampleKey = null;
#endif
        try
        {
#if UNITY_EDITOR
            // 编辑器内用 AssetDatabase 枚举：覆盖未注册 Addressables 的 prefab
            if (UnityEditor.AssetDatabase.IsValidFolder(folder))
            {
                foreach (var guid in UnityEditor.AssetDatabase.FindAssets("t:Prefab", new[] { folder })
                    .Concat(UnityEditor.AssetDatabase.FindAssets("t:Model", new[] { folder })).Distinct())
                {
                    var path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path) && (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                        || TileSkinCatalog.Current.Find(guid) != null)) prefabAddrs.Add(path);
                }
            }
#else
            // 界面刚创建就点刷新时 Addressables 可能尚未初始化，locator 列表为空
            if (!Addressables.ResourceLocators.Any())
                Addressables.InitializeAsync().WaitForCompletion();

            foreach (var locator in Addressables.ResourceLocators)
            {
                locatorCount++;
                foreach (var keyObj in locator.Keys)
                {
                    var key = keyObj as string;
                    if (key == null) continue;
                    if (sampleKey == null && key.StartsWith(DefaultFolder, StringComparison.OrdinalIgnoreCase))
                        sampleKey = key;
                    if (!key.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
                    var ext = System.IO.Path.GetExtension(key);
                    if (ext != "" && !ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    if (locator.Locate(key, typeof(GameObject), out _))
                        prefabAddrs.Add(key);
                }
            }
#endif
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[SkinBrushRT] 枚举皮肤目录失败：{e.Message}");
        }
        if (!TileSkinPacks.Available)
            prefabAddrs.RemoveAll(a => TileSkinCatalog.Current.Find(a)?.theme == TileSkinPacks.Theme);
        prefabAddrs.Sort();

        // 保留原选中项（按地址找回），否则回到第一个
        var uniq = prefabAddrs.Distinct().ToList();
        prefabAddrs.Clear();
        prefabAddrs.AddRange(uniq);
        brushIndex = 0;
        if (prev != null)
        {
            int idx = prefabAddrs.FindIndex(a => a == prev);
            if (idx >= 0) brushIndex = idx;
        }
        listScroll = 0;
        BuildGroups();
        RebuildList();
        RefreshBrushLabel();
        if (prefabAddrs.Count > 0) ShowPreviewForCurrentBrush();
        SetStatus(prefabAddrs.Count > 0
            ? $"可用皮肤：{prefabAddrs.Count} 款，其中外置 {customCount} 款"
#if UNITY_EDITOR
            : $"未找到皮肤：{folder}");
#else
            : $"未找到皮肤：{folder}\nlocator={locatorCount} 个，地址样例：{(sampleKey ?? "无")}");
#endif
    }

    /// <summary>
    /// 分组键 = 前缀名：displayName 里最后一个「·」之前的部分
    /// （内置 `黑流树海·花海·低地003` → `黑流树海·花海`；外部包 `愚人号·低地001` → `愚人号`）。
    /// 没有「·」时回退目录里的 groupName；都没有 → 直接列在顶层。
    /// </summary>
    void BuildGroups()
    {
        groupKeys = new string[prefabAddrs.Count];
        var count = new Dictionary<string, int>();
        for (int i = 0; i < prefabAddrs.Count; i++)
        {
            var key = GroupKeyOf(i);
            groupKeys[i] = key;
            if (key == null) continue;
            count.TryGetValue(key, out var n);
            count[key] = n + 1;
        }
        // 只有 1 个条目的"组"不折叠：按无法分类直接列出
        for (int i = 0; i < groupKeys.Length; i++)
            if (groupKeys[i] != null && count[groupKeys[i]] < 2) groupKeys[i] = null;
    }

    string GroupKeyOf(int i)
    {
        var addr = prefabAddrs[i];
        var e = TileSkinCatalog.Current.Find(addr);
        var name = e != null && !string.IsNullOrEmpty(e.displayName) ? e.displayName : NameOf(addr);
        int cut = name.LastIndexOf('·');
        if (cut > 0) return name.Substring(0, cut).Trim();
        if (e != null && !string.IsNullOrEmpty(e.groupName)) return e.groupName.Trim();
        return null;
    }

    /// <summary>
    /// 重建列表（不分内置/外部包）：
    ///   ① 先放**分组**（按首次出现顺序，**默认折叠**，展开后组内条目跟在其标题下）；
    ///   ② 再把分不出组的**单独皮肤**接在全部组之后。
    /// </summary>
    void RebuildList()
    {
        if (listContent == null) return;
        listContent.RemoveChildren();
        listRows.Clear();
        rowItems.Clear();
        rowGroups.Clear();
        if (listTitle != null) listTitle.text = $"可用皮肤 {prefabAddrs.Count}";

        float w = ListWidth - ScrollbarWidth - ScrollbarGap;
        float y = 0f;

        // ① 分组：组顺序 = 在列表里首次出现的顺序（列表本身按地址排序 → 等价于按包名排）
        var groupOrder = new List<string>();
        if (groupKeys != null)
            foreach (var g in groupKeys)
                if (g != null && !groupOrder.Contains(g)) groupOrder.Add(g);

        foreach (var g in groupOrder)
        {
            int members = 0;
            for (int j = 0; j < groupKeys.Length; j++) if (groupKeys[j] == g) members++;
            bool isExpanded = expanded.Contains(g);
            AddGroupRow(g, members, isExpanded, w, y);
            y += ItemH;
            if (!isExpanded) continue;
            for (int j = 0; j < groupKeys.Length; j++)
                if (groupKeys[j] == g) { AddItemRow(j, w, y); y += ItemH; }
        }

        // ② 分不出组的单独皮肤：统一排在所有分组之下
        for (int i = 0; i < prefabAddrs.Count; i++)
        {
            if (groupKeys != null && i < groupKeys.Length && groupKeys[i] != null) continue;
            AddItemRow(i, w, y);
            y += ItemH;
        }

        listContent.SetSize(w, Mathf.Max(y, 1f));
        ApplyListScroll();
        RefreshListHighlight();
    }

    void AddGroupRow(string key, int members, bool isExpanded, float w, float y)
    {
        var btn = MakeButton(listContent, (isExpanded ? "▾ " : "▸ ") + Ellipsize(key, 18) + $"  ({members})",
            0, y, w, ItemH - 2, () =>
            {
                if (expanded.Contains(key)) expanded.Remove(key); else expanded.Add(key);
                RebuildList();
            });
        SetButtonFill(btn, Lab.Pale);
        var t = btn.GetChildAt(1) as GTextField;
        if (t != null) { t.align = AlignType.Left; t.x = 4; t.SetSize(btn.width - 8, btn.height); }
        listRows.Add(btn);
        rowItems.Add(-1);
        rowGroups.Add(key);
    }

    void AddItemRow(int i, float w, float y)
    {
        int idx = i;
        float indent = groupKeys != null && i < groupKeys.Length && groupKeys[i] != null ? 14f : 0f;
        var label = TileSkinCatalog.Current.Find(prefabAddrs[i])?.displayName ?? NameOf(prefabAddrs[i]);
        var btn = MakeButton(listContent, label, indent, y, w - indent, ItemH - 2, () =>
        {
            brushIndex = idx;
            RefreshListHighlight();
            RefreshBrushLabel();
            SetStatus($"当前皮肤：{CurrentBrushName()}");
            ShowPreviewForCurrentBrush();
        });
        var t = btn.GetChildAt(1) as GTextField;
        if (t != null) { t.align = AlignType.Left; t.x = 4; t.SetSize(btn.width - 8, btn.height); }
        listRows.Add(btn);
        rowItems.Add(i);
        rowGroups.Add(null);
    }

    void RefreshListHighlight()
    {
        for (int i = 0; i < listRows.Count; i++)
        {
            if (rowItems[i] < 0) continue; // 分组头不参与高亮
            SetButtonFill(listRows[i], rowItems[i] == brushIndex
                ? Lab.Green
                : Lab.Paper);
        }
    }

    void ApplyListScroll()
    {
        if (listContent == null) return;
        float contentH = listContent.height;
        float maxScroll = Mathf.Max(0, contentH - listViewH);
        listScroll = Mathf.Clamp(listScroll, 0, maxScroll);
        listContent.SetXY(0, -listScroll);
        sbTrack.visible = maxScroll > 0;
        if (!sbTrack.visible)
        {
            sbDragging = false;
            return;
        }
        sbThumb.height = Mathf.Clamp(listViewH * listViewH / contentH, MinThumbHeight, listViewH);
        sbThumb.y = listScroll / maxScroll * (listViewH - sbThumb.height);
    }

    void ScrollFromThumb(float y)
    {
        float travel = listViewH - sbThumb.height;
        if (travel <= 0) return;
        listScroll = Mathf.Clamp01(y / travel) * (listContent.height - listViewH);
        ApplyListScroll();
    }

    // ================= 同步 / 全局 =================

    void SyncToMapInfo()
    {
        var viewData = UI_MapBuilder.Instance;
        var mm = MapManager.Instance;
        if (viewData == null || viewData.MapInfo == null || viewData.MapInfo.GridInfos == null || mm == null)
        { SetStatus("需在运行中的造图界面且已加载/新建地图"); return; }
        int n = GridSkinData.SyncSkinsToGridInfos(viewData.MapInfo.GridInfos,
            mm.GetComponentsInChildren<MapGrid>());
        SetStatus($"已同步 {n} 格到 MapInfo（点「保存」时也会自动强制同步一次）");
    }

    internal float ModelLibraryWidth => leftPanel.width * leftPanel.scaleX;

    // 两侧面板各自悬浮。子控件使用局部尺寸，整个工作区仅按可用空间缩放一次。
    internal void LayoutPanels()
    {
        var area = view.WorkArea;
        if (area.width <= 0 || area.height <= 0) return;
        const float h = 644f;
        float scale = Mathf.Min(Application.isMobilePlatform ? 1.3f : 1.12f,
            Mathf.Min(area.height / h, area.width * .43f / (LeftW + RightW)));
        panel.SetSize(view.width, view.height);
        leftPanel.SetScale(scale, scale);
        rightPanel.SetScale(scale, scale);
        leftPanel.SetXY(area.x, area.y);
        rightPanel.SetXY(area.xMax - RightW * scale, area.y);
        leftPanel.SetSize(LeftW, h);
        rightPanel.SetSize(RightW, h);
        leftShadow.SetSize(LeftW, h);
        rightShadow.SetSize(RightW, h);
        footer.xy = view.DockOrigin;
        foldLeft.SetXY(area.x, leftPanel.y);
        foldRight.SetXY(area.xMax - foldRight.width, rightPanel.y);

        previewBox.SetXY(0, Heading);
        previewBox.SetSize(LeftW, PreviewBoxH);
        float listH = h - Heading - PreviewBoxH - 6f;
        listBox.SetXY(0, Heading + PreviewBoxH + 6f);
        listBox.SetSize(LeftW, listH);

        listViewH = Mathf.Max(60f, listH - ListHeaderH - 4f);
        listComp.SetXY(8, ListHeaderH);
        listComp.SetSize(ListWidth, listViewH);
        ((Container)listComp.displayObject).clipRect = new Rect(0f, 0f, ListWidth, listViewH);
        sbTrack.SetXY(ListWidth - ScrollbarWidth, 0);
        sbTrack.SetSize(ScrollbarWidth, listViewH);

        // 右：页签 + 页面 + 底部开关/状态
        float toggleY = h - StatusH - 40f;
        statusBg.SetXY(8, h - StatusH);
        if (brushOnBtn != null) brushOnBtn.SetXY(8f, toggleY);
        if (statusText != null)
        {
            statusText.SetXY(14f, h - StatusH + 4f);
            statusText.SetSize(RightW - 28f, StatusH - 12f);
        }
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i] == null) continue;
            pages[i].SetXY(0, Heading + TabH + 10f);
            pages[i].SetSize(RightW, toggleY - pages[i].y - 4);
        }

        leftBg.SetSize(LeftW, h);
        rightBg.SetSize(RightW, h);
        listBg.SetSize(LeftW, listH);
        ApplyListScroll();
    }

    /// <summary>指针是否压在左侧皮肤面板 / 右侧操作面板上（自算矩形，不依赖 touchTarget）</summary>
    bool IsPointerOnBrushUI()
    {
        if (panel == null || panel.parent == null) return false;
        var pt = Stage.inst.touchPosition;
        for (int i = 0; i < 2; i++)
        {
            var p = i == 0 ? leftPanel : rightPanel;
            if (p == null || !p.visible) continue;
            if (p.LocalToGlobal(new Rect(0f, 0f, p.width, p.height)).Contains(pt)) return true;
        }
        return false;
    }

    /// <summary>面板当前是否可见（未安装/功能关闭时为 false）</summary>
    public static bool IsVisible
    {
        get { return Instance != null && Instance.panel != null && Instance.panel.visible; }
    }

    /// <summary>切换面板显隐，返回切换后的可见状态（造图界面按钮 + T 键共用）</summary>
    public static bool ToggleVisible()
    {
        var inst = Instance;
        if (inst == null || inst.panel == null) return false;
        inst.SetPanelVisible(!inst.panel.visible);
        return inst.panel.visible;
    }

    /// <summary>显式设置面板显隐</summary>
    public static void SetVisible(bool visible)
    {
        var inst = Instance;
        if (inst == null || inst.panel == null) return;
        inst.SetPanelVisible(visible);
    }

    bool catalogReady;

    void SetPanelVisible(bool visible)
    {
        if (panel == null || panel.visible == visible || (visible && !view.CanOpenBrush)) return;
        EndStrokeBatch();
        pickSceneTemplate = listDragging = sbDragging = false;
        panel.visible = visible;
        RefreshToggleVisual();
        view.LayoutWorkspace();
        RefreshMode();
        if (previewRig != null) previewRig.SetActive(visible);
        if (!visible) return;
        if (!catalogReady)
        {
            RefreshPrefabs();
            catalogReady = true;
        }
        else if (brushIndex >= 0 && brushIndex < prefabAddrs.Count)
            ShowPreviewForCurrentBrush();
    }

    /// <summary>指针是否压在皮肤笔刷面板上（供其它系统查询：造图界面相机滚轮缩放要避开它）</summary>
    public static bool IsPointerOverBrushUI()
    {
        var inst = Instance;
        if (inst == null || inst.panel == null || !inst.panel.visible || inst.panel.parent == null) return false;
        return inst.IsPointerOnBrushUI();
    }

    // ================= 面板构建（纯代码 FairyGUI） =================

    void BuildSelection()
    {
        selection = new GComponent { touchable = false, visible = false };
        selection.SetSize(80, 80);
        panel.AddChild(selection);
        foreach (int x in new[] { 0, 1 })
            foreach (int y in new[] { 0, 1 })
            {
                Lab.Rect(selection, x * 64, y * 76, 16, 4, Lab.Orange);
                Lab.Rect(selection, x * 76, y * 64, 4, 16, Lab.Orange);
            }
        Lab.Rect(selection, 0, -34, 80, 28, Lab.Ink);
        coordinate = Lab.Label(selection, "", 0, -34, 80, 28, 16, Lab.Paper, true);
        coordinate.align = AlignType.Center;
    }

    // 仅投影显示，既不改地块材质，也不向场景添加碰撞体。
    void LateUpdate()
    {
        if (panel == null || !panel.visible || !view.visible) return;
        if (page != 1 || selectedGrid == null || Screen.width == 0) { selection.visible = false; return; }
        var cam = Camera.main;
        if (cam == null) { selection.visible = false; return; }
        var pos = selectedGrid.transform.position;
        var point = cam.WorldToScreenPoint(pos);
        var local = view.GlobalToLocal(new Vector2(point.x, Screen.height - point.y));
        selection.visible = point.z > 0 && local.x >= 0 && local.x < view.width
            && local.y >= 0 && local.y < view.height;
        if (!selection.visible) return;
        float tile = Mathf.Abs(cam.WorldToScreenPoint(pos + Vector3.right).x - point.x);
        float size = Mathf.Clamp(tile * view.width / Screen.width, 44, 158);
        selection.SetScale(size / 80, size / 80);
        selection.SetXY(local.x - size / 2, local.y - size / 2);
    }

    void BuildPanel()
    {
        panel = new GComponent();
        // 容器本身不吃点击：opaque=false 且不设 hitArea → 空白处 HitTest 返回 null，点击穿到场景；
        // 只有左右两块子面板（各自 opaque=true）才是命中目标。
        // ★ 不能改成 touchable=false：FairyGUI 的 DisplayObject.InternalHitTest 在 touchable=false 时
        //   直接返回 null，连子物体一起失去命中（按钮/输入框/列表全都点不动）。
        panel.opaque = false;
        panel.visible = false;

        BuildSelection();
        BuildLeftPanel();
        BuildRightPanel();
        BuildFoldControls();

        view.MountBrush(panel);
        RefreshPageVisual();
        RefreshToggleVisual();
        RefreshRotLabel();
        UpdateLayerLabel();
        RefreshBrushLabel();
        RefreshMode();
    }

    // ---- 左：皮肤预览 + 可用皮肤列表 ----

    void BuildLeftPanel()
    {
        leftPanel = new GComponent();
        panel.AddChild(leftPanel);
        leftPanel.SetSize(LeftW, 600);
        leftPanel.opaque = true;
        // 外框与标题分开，折叠时连同阴影一起隐藏。
        leftShadow = Lab.Rect(leftPanel, 3, 6, LeftW, 600, Lab.Shade);
        leftBg = AddRect(leftPanel, 0, 0, LeftW, 600,
            Lab.Panel, Lab.Rule);

        Lab.Label(leftPanel, "模型库", 12, 0, 190, Heading, 21, Lab.Ink, true);
        Lab.Rect(leftPanel, 8, Heading - 1, LeftW - 16, 1, Lab.Rule);
        // ===== 上：预览 =====
        previewBox = new GComponent();
        leftPanel.AddChild(previewBox);
        previewBox.SetSize(LeftW, PreviewBoxH);
        AddRect(previewBox, 0, 0, LeftW, PreviewBoxH,
            Color.clear, Lab.Rule);
        previewTitle = MakeText(previewBox, "预览", 8, 4, LeftW - 16, 13, Lab.Ink);
        Lab.Type(previewTitle, 16, Lab.Ink);
        previewTitle.autoSize = AutoSizeType.Shrink;
        previewTitle.singleLine = true;

        previewRT = new RenderTexture(PreviewRT, PreviewRT, 24);
        previewLoader = new GLoader();

        Lab.Rect(previewBox, 8, 4, LeftW - 16, PreviewImg, Lab.Pale);
        previewTitle.SetXY(10, PreviewImg + 8);
        previewLoader.SetXY((LeftW - PreviewImg) * 0.5f, 4);
        previewBox.AddChild(previewLoader);
        previewLoader.SetSize(PreviewImg, PreviewImg);
        previewLoader.fill = FillType.ScaleFree; // 正方形 RT ↔ 正方形内容区，等比不变形
        previewLoader.align = AlignType.Center;
        previewLoader.verticalAlign = VertAlignType.Middle;
        previewLoader.texture = new NTexture(previewRT);

        // ===== 下：可用皮肤列表 =====
        listBox = new GComponent();
        leftPanel.AddChild(listBox);
        listBox.SetSize(LeftW, 300);
        listBg = AddRect(listBox, 0, 0, LeftW, 300,
            Color.clear, Lab.Rule);
        listTitle = MakeText(listBox, "可用皮肤", 8, 5, LeftW - 204, 13, Lab.Ink);
        MakeButton(listBox, "折叠全部", LeftW - 136, 3, 62, 22, () =>
        {
            expanded.Clear();
            listScroll = 0;
            RebuildList();
        });
        MakeButton(listBox, "展开全部", LeftW - 70, 3, 62, 22, () =>
        {
            expanded.Clear();
            if (groupKeys != null)
                foreach (var g in groupKeys) if (g != null) expanded.Add(g);
            RebuildList();
        });
        MakeButton(listBox, "刷新", LeftW - 188, 3, 48, 22, () =>
        {
            folder = NormalizeFolder(string.IsNullOrEmpty(inFolder?.text) ? DefaultFolder : inFolder.text);
            if (inFolder != null) inFolder.text = folder;
            RefreshPrefabs();
        });

        listComp = new GComponent { opaque = true };
        listBox.AddChild(listComp);
        listContent = new GComponent();
        listComp.AddChild(listContent);
        listContent.SetSize(ListWidth - ScrollbarWidth - ScrollbarGap, 0);

        listComp.displayObject.AddEventListener("onMouseWheel", (EventContext ec) =>
        {
            // 方向：FairyGUI 的约定是 mouseWheelDelta > 0 = 往下滚（ScrollPane 内部就是 posY += step * delta，
            //   而内容坐标 = -posY），所以这里必须**加法**；写减法会变成"滚轮往上、列表却往下跑"。
            // 灵敏度：一格滚轮 ≈ 1.5 行（原来 240px ≈ 9 行，一动就滑到顶/底）；
            //   单次事件再钳到 ±3 行，避免高精度滚轮/触控板一帧甩出很远。
            float delta = Mathf.Clamp(ec.inputEvent.mouseWheelDelta, -3f, 3f);
            listScroll += delta * ItemH * 1.5f;
            ApplyListScroll();
        });
        listComp.onTouchBegin.Add((EventContext ec) =>
        {
            listDragging = true;
            listLastY = listComp.GlobalToLocal(Stage.inst.touchPosition).y;
            ec.CaptureTouch();
            ec.StopPropagation();
        });
        listComp.onTouchMove.Add((EventContext ec) =>
        {
            if (!listDragging) return;
            float y = listComp.GlobalToLocal(Stage.inst.touchPosition).y;
            listScroll -= y - listLastY;
            listLastY = y;
            ApplyListScroll();
        });
        listComp.onTouchEnd.Add((EventContext ec) => listDragging = false);

        // 滑块始终在轨道内部，滚动只改变它的局部 Y 坐标。
        sbTrack = new GComponent { opaque = true, visible = false };
        listComp.AddChild(sbTrack);
        sbTrack.SetSize(ScrollbarWidth, listViewH);
        Lab.Rect(sbTrack, 0, 0, ScrollbarWidth, listViewH, Lab.Pale)
            .AddRelation(sbTrack, RelationType.Height);
        sbThumb = AddRect(sbTrack, 0, 0, ScrollbarWidth, MinThumbHeight, Lab.Green, Color.clear);
        sbTrack.onTouchBegin.Add((EventContext ec) =>
        {
            ScrollFromThumb(sbTrack.GlobalToLocal(Stage.inst.touchPosition).y - sbThumb.height / 2);
            ec.StopPropagation();
        });
        sbThumb.onTouchBegin.Add((EventContext ec) =>
        {
            sbDragging = true;
            sbDragStartY = sbTrack.GlobalToLocal(Stage.inst.touchPosition).y;
            sbDragStartThumbY = sbThumb.y;
            ec.CaptureTouch();
            ec.StopPropagation();
        });
        sbThumb.onTouchMove.Add((EventContext ec) =>
        {
            if (!sbDragging) return;
            float y = sbTrack.GlobalToLocal(Stage.inst.touchPosition).y;
            ScrollFromThumb(sbDragStartThumbY + y - sbDragStartY);
        });
        sbThumb.onTouchEnd.Add((EventContext ec) => sbDragging = false);
    }

    // ---- 右：3 个子页面 ----

    void BuildRightPanel()
    {
        rightPanel = new GComponent();
        panel.AddChild(rightPanel);
        rightPanel.SetSize(RightW, 600);
        rightPanel.opaque = true;
        rightShadow = Lab.Rect(rightPanel, 3, 6, RightW, 600, Lab.Shade);
        rightBg = AddRect(rightPanel, 0, 0, RightW, 600,
            Lab.Panel, Lab.Rule);

        Lab.Label(rightPanel, "属性编辑", 12, 0, 190, Heading, 21, Lab.Ink, true);
        // 页签
        float tw = (RightW - 16f - 8f) / 3f;
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            pageBtns[i] = MakeButton(rightPanel, PageNames[i], 8f + i * (tw + 4f), Heading, tw, TabH, () => SelectPage(idx));
        }

        pages[0] = new GComponent();
        pages[1] = new GComponent();
        pages[2] = new GComponent();
        for (int i = 0; i < 3; i++)
        {
            rightPanel.AddChild(pages[i]);
            pages[i].SetXY(0, Heading + TabH + 10f);
            pages[i].SetSize(RightW, 420f);
        }

        BuildQuickPage(pages[0]);
        BuildPrecisePage(pages[1]);
        BuildMiscPage(pages[2]);

        // 场景操作总开关（右侧面板底部）
        brushOnBtn = MakeButton(rightPanel, "场景操作：开", 8f, 460f, RightW - 16f, 34f, ToggleSceneInput);

        // 状态栏
        statusBg = Lab.Rect(rightPanel, 8, 0, RightW - 16, StatusH - 8, Lab.Pale);
        statusText = MakeText(rightPanel, "", 8f, 492f, RightW - 16f, 12, Lab.Green);
        statusText.SetSize(RightW - 28f, StatusH - 12f);
        statusText.singleLine = false;
        statusText.autoSize = AutoSizeType.Shrink;
    }

    void BuildFoldControls()
    {
        footer = new GComponent { opaque = false };
        panel.AddChild(footer);
        footer.SetSize(762, 68);
        var undo = MakeButton(footer, "撤销", 326, 9, 78, 50, DoUndo);
        SetButtonFill(undo, Lab.Ink);
        collapsedToggle = MakeButton(footer, "", 410, 9, 182, 50, ToggleSceneInput);
        Lab.Type((GTextField)undo.GetChildAt(1), 20, Lab.Paper);
        Lab.Type((GTextField)collapsedToggle.GetChildAt(1), 17, Lab.Paper);

        MakeButton(leftPanel, "收起  −", LeftW - 78, 6, 70, 29, () => TogglePanel(leftPanel));
        MakeButton(rightPanel, "收起  −", RightW - 78, 6, 70, 29, () => TogglePanel(rightPanel));
        foldLeft = MakeButton(panel, "展开模型", 0, 0, 122, 48, () => TogglePanel(leftPanel));
        foldRight = MakeButton(panel, "展开工具", 0, 0, 122, 48, () => TogglePanel(rightPanel));
        RefreshToggleVisual();
    }

    void TogglePanel(GComponent side)
    {
        listDragging = sbDragging = false;
        side.visible = !side.visible;
        RefreshToggleVisual();
    }

    void ToggleSceneInput()
    {
        EndStrokeBatch();
        pickSceneTemplate = false;
        brushOn = !brushOn;
        RefreshToggleVisual();
        RefreshMode();
        SetStatus(page == 1 ? ToolHint() : brushOn ? "场景操作已开启" : "场景操作已关闭，面板仍可使用");
    }

    void BuildQuickPage(GComponent p)
    {
        float w = RightW - 16f;

        MakeText(p, "当前皮肤", 8, 0, 100, 12, TextGray());
        brushLabel = MakeText(p, "（未选皮肤）", 8, 22, w, 13, Lab.Green);
        brushLabel.singleLine = true;

        MakeText(p, "四类地块一键替换（全图该类型 · 隐藏白模）", 8, 48, w, 12, TextGray());
        for (int i = 0; i < 4; i++)
        {
            int slot = i;
            quickTypeBtns[i] = MakeButton(p, BasicLabels[i] + "  一键替换", 8, 66 + i * 30, w, 26,
                () => QuickReplaceType(slot));
        }

        MakeText(p, "旋转快捷键（±90°，选中格会同步旋转）", 8, 194, w, 12, TextGray());
        for (int axis = 0; axis < 3; axis++)
        {
            float y = 212 + axis * 30;
            int a = axis;
            rotBtns[axis * 2] = MakeButton(p, RotNames[axis * 2], 8, y, (w - 6f) * 0.5f, 26, () => RotatePreset(a, -90f));
            rotBtns[axis * 2 + 1] = MakeButton(p, RotNames[axis * 2 + 1], 8 + (w - 6f) * 0.5f + 6f, y, (w - 6f) * 0.5f, 26,
                () => RotatePreset(a, 90f));
        }
        rotLabel = MakeText(p, "", 8, 306, w, 12, Lab.Green);

        var hint = MakeText(p, "整格替换会移除旧叠加层并隐藏白模。\n"
                            + "要保留已有模型，请用「精确」里的「组合」。", 8, 330, w, 12, Lab.Quiet);
        hint.singleLine = false;
        hint.height = 64f;
    }

    static void ToolIcon(GComponent b, PreciseTool tool)
    {
        float x = (b.width - 22) / 2;
        void Bar(float dx, float dy, float w, float h) => Lab.Rect(b, x + dx, 7 + dy, w, h, Lab.Ink);
        void Box(float dx, float dy, float w, float h)
        {
            Bar(dx, dy, w, 2); Bar(dx, dy + h - 2, w, 2);
            Bar(dx, dy, 2, h); Bar(dx + w - 2, dy, 2, h);
        }
        switch (tool)
        {
            case PreciseTool.Select:
                foreach (int a in new[] { 0, 1 })
                    foreach (int c in new[] { 0, 1 })
                    {
                        Bar(a * 15, c * 19, 7, 2);
                        Bar(a * 19, c * 15, 2, 7);
                    }
                break;
            case PreciseTool.Replace:
                Bar(0, 4, 18, 2); Bar(4, 15, 18, 2);
                Lab.Polygon(b, x + 15, 7, 7, 10, Lab.Ink, new Vector2(0, 0), new Vector2(7, 5), new Vector2(0, 10));
                Lab.Polygon(b, x, 18, 7, 10, Lab.Ink, new Vector2(7, 0), new Vector2(7, 10), new Vector2(0, 5));
                break;
            case PreciseTool.Combine:
                Box(0, 10, 12, 11); Box(10, 10, 12, 11); Box(5, 1, 12, 11);
                break;
            case PreciseTool.Delete:
                Bar(1, 3, 20, 2); Bar(8, 0, 6, 2); Box(4, 6, 14, 15); Bar(10, 9, 2, 8);
                break;
            case PreciseTool.Clear:
                Bar(2, 3, 16, 2); Bar(17, 3, 2, 16); Bar(2, 17, 16, 2); Bar(2, 12, 2, 7);
                Lab.Polygon(b, x, 7, 7, 10, Lab.Ink, new Vector2(7, 0), new Vector2(7, 10), new Vector2(0, 5));
                break;
        }
        var caption = (GTextField)b.GetChildAt(1);
        caption.y = 29;
        caption.height = 23;
    }

    void BuildPrecisePage(GComponent p)
    {
        float w = RightW - 16f;

        layerLabel = MakeText(p, "选中格：（未选中）", 8, 3, w - 70, 13, Lab.Green);
        layerLabel.singleLine = true;
        MakeButton(p, "◀", w - 8 - 62, 0, 28, 24, () => CycleLayer(-1));
        MakeButton(p, "▶", w - 8 - 30, 0, 28, 24, () => CycleLayer(1));

        float ow = (w - (toolButtons.Length - 1) * 5f) / toolButtons.Length;
        for (int i = 0; i < toolButtons.Length; i++)
        {
            var tool = (PreciseTool)i;
            toolButtons[i] = MakeButton(p, ToolNames[i], 8 + i * (ow + 5f), 32, ow, 55, () =>
            {
                preciseTool = tool;
                RefreshTools();
                SetStatus(ToolHint());
            });
            ToolIcon(toolButtons[i], tool);
        }
        RefreshTools();

        Lab.Rect(p, 8, 97, w, 1, Lab.Rule);
        for (int i = 0; i < 3; i++)
            Lab.Label(p, "XYZ"[i].ToString(), 92 + i * 82, 100, 76, 22, 14, Lab.Quiet, true).align = AlignType.Center;
        Lab.Label(p, "位置", 10, 125, 74, 26, 15, Lab.Ink);
        Lab.Label(p, "旋转 °", 10, 157, 74, 26, 15, Lab.Ink);
        Lab.Label(p, "缩放", 10, 189, 74, 26, 15, Lab.Ink);
        inOffX = MakeInput(p, "0", 92, 125, 76, 26);
        inOffY = MakeInput(p, "0", 174, 125, 76, 26);
        inOffZ = MakeInput(p, "0", 256, 125, 76, 26);
        inRotX = MakeInput(p, "0", 92, 157, 76, 26);
        inRotY = MakeInput(p, "0", 174, 157, 76, 26);
        inRotZ = MakeInput(p, "0", 256, 157, 76, 26);
        inSclX = MakeInput(p, "1", 92, 189, 76, 26);
        inSclY = MakeInput(p, "1", 174, 189, 76, 26);
        inSclZ = MakeInput(p, "1", 256, 189, 76, 26);
        MakeButton(p, "读取该层", 8, 222, 104, 26, ReadLayerToPreset);
        MakeButton(p, "清零预设", 118, 222, 104, 26, () =>
        {
            SetInput(inOffX, 0); SetInput(inOffY, 0); SetInput(inOffZ, 0);
            SetInput(inRotX, 0); SetInput(inRotY, 0); SetInput(inRotZ, 0);
            SetInput(inSclX, 1); SetInput(inSclY, 1); SetInput(inSclZ, 1);
            RefreshRotLabel();
            SetStatus("预设已清零（缩放=1）");
        });

        MakeButton(p, "应用到该层", 228, 222, 104, 26, ApplyPresetToLayer);

        MakeButton(p, "重置该层", 8, 254, (w - 12f) / 3f, 26, ResetLayer);
        MakeButton(p, "重新贴合", 8 + (w - 12f) / 3f + 6f, 254, (w - 12f) / 3f, 26, DoRefitSelected);
        MakeButton(p, "诊断当前格", 8 + 2 * ((w - 12f) / 3f + 6f), 254, (w - 12f) / 3f, 26, DoDiagnose);

        float half = (w - 6f) * 0.5f;
        autoFitBtn = MakeButton(p, "贴合Y：开", 8, 290, half, 24, () =>
        {
            autoFit = !autoFit;
            RefreshToggleVisual();
            SetStatus(autoFit
                ? "自动贴合：开\n地面块 → 包围盒顶面贴地面块顶面；高台块 → 包围盒底面贴地面平面"
                : "自动贴合：关\n只按锚点+基准+预设摆放");
        });
        autoFitXZBtn = MakeButton(p, "纠错XZ：开", 8 + half + 6f, 290, half, 24, () =>
        {
            autoFitXZ = !autoFitXZ;
            RefreshToggleVisual();
            SetStatus(autoFitXZ
                ? "水平纠错(XZ)：开 —— 皮肤包围盒中心对齐格子中心"
                : "水平纠错(XZ)：关 —— X/Z 只按模型基准 + 预设偏移摆放");
        });
        hideBtn = MakeButton(p, "隐藏白膜：开", 8, 320, half, 24, () =>
        {
            hideOriginal = !hideOriginal;
            RefreshToggleVisual();
        });
        anchorBtn = MakeButton(p, "锚点：表面", 8 + half + 6f, 320, half, 24, () =>
        {
            brushAnchor = brushAnchor == SkinAnchor.TileSurface ? SkinAnchor.TileCenter
                : brushAnchor == SkinAnchor.TileCenter ? SkinAnchor.GridOrigin
                : SkinAnchor.TileSurface;
            RefreshToggleVisual();
            SetStatus($"笔刷锚点：{AnchorName(brushAnchor)}\n{AnchorHint(brushAnchor)}");
        });
        stripBtn = MakeButton(p, "剥离碰撞体：开", 8, 350, half, 24, () =>
        {
            stripColliders = !stripColliders;
            RefreshToggleVisual();
        });

        var hint = MakeText(p, "选好工具后点击或拖动地图，松手结束一笔。\n"
                            + "删除只移除顶层，重置清空整格。",
            8, 380, w, 12, Lab.Quiet);
        hint.singleLine = false;
        hint.height = 56f;
        hint.autoSize = AutoSizeType.Shrink;
    }

    void BuildMiscPage(GComponent p)
    {
        float w = RightW - 16f;
        float half = (w - 6f) * 0.5f;

        MakeButton(p, "撤销上一步", 8, 0, half, 26, DoUndo);
        MakeButton(p, "同步到 MapInfo", 8 + half + 6f, 0, half, 26, SyncToMapInfo);

        // 特殊替换
        specBtn = MakeButton(p, "特殊替换点击：关", 8, 32, w, 24, () =>
        {
            specialReplace = !specialReplace;
            RefreshToggleVisual();
            RefreshMode();
            SetStatus(specialReplace
                ? "特殊替换：开 —— 在场景里点一个自由物体选中它\n（格子本体/白膜不可替换）"
                : "特殊替换：关");
        });
        MakeText(p, "目标", 8, 64, 36, 12, TextGray());
        targetLabel = MakeText(p, "（未选中）", 46, 64, w - 210, 13, Lab.Green);
        targetLabel.singleLine = true;
        MakeButton(p, "替换为笔刷", 8 + w - 164f, 60, 78, 24, DoReplaceSceneObject);
        MakeButton(p, "取为笔刷", 8 + w - 80f, 60, 72, 24, () =>
        {
            if (replaceTarget == null) { SetStatus("先用「特殊替换点击」选一个场景物体"); return; }
            sceneTemplate = replaceTarget;
            if (templateLabel != null) templateLabel.text = Ellipsize(replaceTarget.name, 14);
            SetStatus($"已取 {replaceTarget.name} 为笔刷模板");
        });

        // 场景模板
        MakeText(p, "模板", 8, 94, 36, 12, TextGray());
        templateLabel = MakeText(p, "（无）", 46, 94, w - 210, 13, Lab.Green);
        templateLabel.singleLine = true;
        pickTemplateBtn = MakeButton(p, "取场景模板", 8 + w - 164f, 90, 78, 24, () =>
        {
            if (!brushOn) { SetStatus("请先开启场景操作"); return; }
            pickSceneTemplate = true;
            RefreshToggleVisual();
            SetStatus("请在场景中点击一个物体作为笔刷模板\n（无资源地址，战斗内按存档重建时无法还原）");
        });
        MakeButton(p, "清除模板", 8 + w - 80f, 90, 72, 24, () =>
        {
            pickSceneTemplate = false;
            RefreshToggleVisual();
            sceneTemplate = null;
            if (templateLabel != null) templateLabel.text = "（无）";
            SetStatus("已清除场景模板笔刷");
        });

        // 目录
        MakeText(p, "内置资源目录（不影响外置包）", 8, 120, w, 12, TextGray());
        inFolder = MakeInput(p, folder, 8, 142, w - 132f, 22);
        MakeButton(p, "重扫皮肤包", 8 + w - 128f, 142, 68, 22, () =>
        {
            RefreshPrefabs();
            SetStatus($"已重扫皮肤包目录：{CustomTileSkins.Folder}\n可用皮肤 {prefabAddrs.Count} 款");
        });
        MakeButton(p, "应用", 8 + w - 56f, 142, 56, 22, () =>
        {
            folder = NormalizeFolder(string.IsNullOrEmpty(inFolder?.text) ? DefaultFolder : inFolder.text);
            if (inFolder != null) inFolder.text = folder;
            RefreshPrefabs();
        });

        MakeButton(p, "清除全图皮肤", 8, 176, half, 26, DoClearAll);
        MakeButton(p, "折叠/展开全部", 8 + half + 6f, 176, half, 26, () =>
        {
            bool anyOpen = expanded.Count > 0;
            expanded.Clear();
            if (!anyOpen && groupKeys != null)
                foreach (var g in groupKeys) if (g != null) expanded.Add(g);
            RebuildList();
        });

        var hint = MakeText(p, "场景模板仅在当前编辑会话中可用。\n"
                            + "点击「保存」将地图改动写入存档。", 8, 210, w, 12, Lab.Quiet);
        hint.singleLine = false;
        hint.height = 64f;
    }

    // ---- 页签 / 模式 ----

    void SelectPage(int idx)
    {
        pickSceneTemplate = false;
        page = Mathf.Clamp(idx, 0, 2);
        RefreshToggleVisual();
        RefreshPageVisual();
        RefreshMode();
        SetStatus(page == 0
            ? "点击或拖动地块，整格替换为当前皮肤。"
            : page == 1
                ? ToolHint()
                : "其他：撤销、特殊替换、场景模板、目录与全局操作");
    }

    void RefreshPageVisual()
    {
        for (int i = 0; i < 3; i++)
        {
            if (pageBtns[i] != null)
                SetButtonFill(pageBtns[i], page == i ? Lab.Green : Lab.Paper);
            if (pages[i] != null) pages[i].visible = page == i;
        }
    }

    /// <summary>把当前页签翻译成"场景点击语义"：快速=替换、精确=当前工具、其他=可选的特殊替换</summary>
    void RefreshMode()
    {
        if (panel == null || !panel.visible || !brushOn) mode = -1;
        else if (page == 0) mode = 0;
        else if (page == 1) mode = 3;
        else mode = specialReplace ? 2 : -1;
        strokeGrids.Clear();
    }

    void RefreshTools()
    {
        for (int i = 0; i < toolButtons.Length; i++)
            SetButtonFill(toolButtons[i], i == (int)preciseTool
                ? Lab.Orange : Lab.Paper);
        RefreshToggleVisual();
    }

    string ToolHint()
    {
        if (!brushOn) return "场景操作已关闭，开启后使用当前工具";
        if (preciseTool == PreciseTool.Select) return "选格：点击格子查看皮肤层，不修改地图";
        return ToolNames[(int)preciseTool] + "笔刷：点击或拖动地图，松手结束一笔";
    }

    void ApplyPreciseTool(MapGrid grid)
    {
        selectedGrid = grid;
        selectedLayer = 0;
        try
        {
            switch (preciseTool)
            {
                case PreciseTool.Select:
                    int count = grid.GetComponent<GridSkinData>()?.SkinLayerCount ?? 0;
                    SetStatus($"已选中格子 ({grid.X},{grid.Y})，共 {count} 层皮肤");
                    break;
                case PreciseTool.Replace: DoReplace(grid); break;
                case PreciseTool.Combine: DoCombine(grid); break;
                case PreciseTool.Delete: DoDelete(grid); break;
                case PreciseTool.Clear: DoClear(grid, $"已重置 ({grid.X},{grid.Y})（清空全部皮肤、恢复白膜）"); break;
            }
        }
        finally { UpdateLayerLabel(); }
    }

    void RefreshBrushLabel()
    {
        if (brushLabel != null) brushLabel.text = Ellipsize(CurrentBrushName(), 22);
    }

    void RefreshToggleVisual()
    {
        ToggleText(hideBtn, "隐藏白膜：" + (hideOriginal ? "开" : "关"), hideOriginal);
        ToggleText(stripBtn, "剥离碰撞体：" + (stripColliders ? "开" : "关"), stripColliders);
        if (anchorBtn != null) ((GTextField)anchorBtn.GetChildAt(1)).text = "锚点：" + AnchorName(brushAnchor);
        ToggleText(autoFitBtn, "贴合Y：" + (autoFit ? "开" : "关"), autoFit);
        ToggleText(autoFitXZBtn, "纠错XZ：" + (autoFitXZ ? "开" : "关"), autoFitXZ);
        SetButtonFill(pickTemplateBtn, pickSceneTemplate ? Lab.Orange : Lab.Paper);
        string action = page == 1 ? ToolNames[(int)preciseTool] : PageNames[page];
        if (page == 2 && pickSceneTemplate) action = "取场景模板";
        else if (page == 2 && specialReplace) action = "特殊替换";
        string label = $"场景操作：{(brushOn ? "开" : "关")} · {action}";
        ToggleText(brushOnBtn, label, brushOn);
        if (footer != null)
        {
            foldLeft.visible = !leftPanel.visible;
            foldRight.visible = !rightPanel.visible;
            ToggleText(collapsedToggle, brushOn ? action + "  /  开" : action + "  /  关", brushOn);
        }
        ToggleText(specBtn, "特殊替换点击：" + (specialReplace ? "开" : "关"), specialReplace);
    }

    static void ToggleText(GComponent btn, string text, bool on)
    {
        if (btn == null) return;
        SetButtonFill(btn, on ? Lab.Green : Lab.Paper);
        var t = btn.GetChildAt(1) as GTextField;
        if (t != null) t.text = text;
    }

    void SetStatus(string s)
    {
        if (statusText != null) statusText.text = s;
    }

    static Color TextGray() { return Lab.Quiet; }

    // ================= FairyGUI 控件辅助 =================

    static GGraph AddRect(GComponent parent, float x, float y, float w, float h, Color fill, Color line)
    {
        var g = new GGraph();
        parent.AddChild(g);
        g.SetXY(x, y);
        g.SetSize(w, h);
        g.DrawRect(w, h, line.a > 0 ? 1 : 0, line, fill);
        return g;
    }

    static GTextField MakeText(GComponent parent, string text, float x, float y, float w, int size, Color color)
    {
        var t = new GTextField();
        parent.AddChild(t);
        t.SetXY(x, y);
        t.SetSize(w, size + 10);
        // ★ 代码创建的 GTextField 默认 autoSize = Both：一赋 text 就撑到自然尺寸，SetSize 失效。
        //   显式关掉后按宽度自动换行。
        t.autoSize = AutoSizeType.None;
        t.textFormat.size = size;
        t.color = color;
        t.text = text;
        return t;
    }

    /// <summary>纯代码按钮：底色矩形 + 居中文本；背景图存进 data 供改色高亮</summary>
    static GComponent MakeButton(GComponent parent, string title, float x, float y, float w, float h, Action onClick)
    {
        var btn = new GComponent { opaque = true };
        parent.AddChild(btn);
        btn.SetXY(x, y);
        btn.SetSize(w, h);

        var bg = new GGraph();
        btn.AddChild(bg);
        bg.SetSize(w, h);
        bg.DrawRect(w, h, 1, Lab.Rule, Lab.Paper);
        btn.data = bg;

        var t = new GTextField();
        btn.AddChild(t);
        t.SetSize(w, h);
        t.autoSize = AutoSizeType.Shrink;
        t.singleLine = true;
        t.touchable = false;
        t.textFormat.size = 15;
        t.color = Lab.Ink;
        t.align = AlignType.Center;
        t.verticalAlign = VertAlignType.Middle;
        t.text = title;

        btn.onRollOver.Add(() => bg.alpha = .78f);
        btn.onRollOut.Add(() => bg.alpha = 1);
        btn.onClick.Add(() => { bg.alpha = 1; onClick(); });
        return btn;
    }

    static void SetButtonFill(GComponent btn, Color fill)
    {
        var bg = btn != null ? btn.data as GGraph : null;
        if (bg == null) return;
        bool dark = fill == Lab.Green || fill == Lab.Ink;
        Lab.Paint(bg, fill, !dark);
        ((GTextField)btn.GetChildAt(1)).color = dark ? Lab.Paper : Lab.Ink;
    }

    static GTextInput MakeInput(GComponent parent, string text, float x, float y, float w, float h)
    {
        AddRect(parent, x, y, w, h, Lab.Field, Lab.Rule);
        var input = new GTextInput();
        parent.AddChild(input);
        input.SetXY(x + 4, y);
        input.SetSize(w - 8, h);
        input.textFormat.size = 15;
        input.color = Lab.Ink;
        input.verticalAlign = VertAlignType.Middle;
        input.text = text;
        return input;
    }
}
