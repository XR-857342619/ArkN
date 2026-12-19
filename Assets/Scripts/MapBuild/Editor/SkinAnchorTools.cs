using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 地图换皮的地块皮肤**编辑器维护工具**（原 SkinBrushWindow.cs / SkinPainter 的编辑器侧残留）：
///   · Tools/地图换皮/皮肤锚点体检（只读报告）—— 量化逐层皮肤与白膜的贴合偏差；
///   · Tools/地图换皮/皮肤锚点迁移 —— 把老图的 Anchor 统一成 TileSurface（可选补偿 Offset.y 保持外观）；
/// 运行时换皮已全部由游戏内笔刷（SkinBrushRuntime）完成，编辑器版笔刷窗口与 SkinPainter 已删除；
/// 需要"无 UI 直接换皮"的代码（如自检 CustomTileCheck）请用运行时安全的 SkinBrushCore。
/// </summary>
static class SkinAnchorTools
{
    // ================= 锚点体检 / 迁移（菜单入口） =================

    static List<MapGrid> CollectAllGrids()
    {
        var mm = MapManager.Instance;
        var grids = mm != null
            ? mm.GetComponentsInChildren<MapGrid>(true)
            : UnityEngine.Object.FindObjectsOfType<MapGrid>();
        return grids.Where(g => g != null).OrderBy(g => g.X).ThenBy(g => g.Y).ToList();
    }

    /// <summary>
    /// 只读体检：逐格逐层打印"皮肤原点 / 锚点 / 白膜顶面 / 皮肤包围盒 / 竖直偏差"，
    /// 用来量化"皮肤 GO 偏离原地块、主要在 Y 轴"到底偏多少、往哪个方向偏。
    /// 报告写到 Temp/SkinAnchorReport.txt（Temp 已被 .gitignore 忽略）。
    /// 不修改任何数据，可随时运行。
    /// </summary>
    [MenuItem("Tools/地图换皮/皮肤锚点体检（只读报告）")]
    static void AuditAnchors()
    {
        var grids = CollectAllGrids();
        var lines = new List<string>();
        var layerCountByAnchor = new Dictionary<SkinAnchor, int>();
        var prefabStat = new Dictionary<string, KeyValuePair<int, float>>(); // prefab -> (层数, Δ合计)
        int skinnedGrids = 0, totalLayers = 0, sunk = 0, floating = 0, okCount = 0;
        float maxAbsDelta = 0f;

        foreach (var g in grids)
        {
            var data = g.GetComponent<GridSkinData>();
            if (data == null) continue;
            var children = data.GetSkinChildren();
            if (children.Count == 0) continue;
            skinnedGrids++;

            var tile = data.FindTileModel();
            float tileLocalY = tile != null ? tile.transform.localPosition.y : 0f;
            float topLocalY = tile != null ? GridSkinData.GetTileTopLocalY(tile.transform, data.transform) : 0f;
            lines.Add($"== 格子 ({g.X},{g.Y})  地块={(data.IsHighTile ? "高台" : "地面")}  白膜={tile?.name ?? "(无)"}  白膜localY={tileLocalY:F3}  顶面localY={topLocalY:F3}  表面世界Y={data.GetTileSurfaceWorldY():F3}  地面平面世界Y={data.GetGroundPlaneWorldY():F3}");

            for (int layer = 0; layer < children.Count; layer++)
            {
                var info = data.GetSkinInfoAt(layer);
                if (info == null) continue;
                totalLayers++;
                int n; layerCountByAnchor.TryGetValue(info.Anchor, out n);
                layerCountByAnchor[info.Anchor] = n + 1;

                // 贴合偏差按地块类型规则算：地面块比"包围盒顶面 vs 白膜顶面"，高台块比"包围盒底面 vs 地面平面"
                float delta = data.GetAutoFitDelta(layer);
                if (Mathf.Abs(delta) <= 0.02f) okCount++;
                else if (delta < 0) sunk++;
                else floating++;
                if (Mathf.Abs(delta) > Mathf.Abs(maxAbsDelta)) maxAbsDelta = delta;

                var key = $"{info.SkinName} [{info.Anchor}]";
                int pn; float pd;
                if (prefabStat.TryGetValue(key, out var kv)) { pn = kv.Key; pd = kv.Value; } else { pn = 0; pd = 0f; }
                prefabStat[key] = new KeyValuePair<int, float>(pn + 1, pd + delta);

                var dxz = data.GetAutoFitDeltaXZ(layer);
                if (Mathf.Abs(dxz.x) > 0.02f || Mathf.Abs(dxz.y) > 0.02f)
                    lines.Add($"   [水平偏差] ΔXZ=({dxz.x:+0.000;-0.000}, {dxz.y:+0.000;-0.000}) —— 建议开「水平纠错」后重新贴合");
                lines.Add("   " + data.DescribeLayer(layer)
                    + $"  Δ={delta:+0.000;-0.000}{(Mathf.Abs(delta) <= 0.02f ? " (贴合)" : (delta < 0 ? " (下沉)" : " (浮空)"))}");
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("==== 皮肤锚点体检报告 ====");
        sb.AppendLine($"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"FeatureFlags.SkinBrush = {FeatureFlags.SkinBrush}（关闭时本次会话不会还原皮肤，体检需在开启后于 Play 中运行）");
        sb.AppendLine($"有皮肤的格子：{skinnedGrids}    皮肤层总数：{totalLayers}");
        sb.AppendLine($"贴合(|Δ|<=0.02)：{okCount}    下沉：{sunk}    浮空：{floating}    最大偏差：{maxAbsDelta:+0.000;-0.000}");
        sb.AppendLine("锚点分布：");
        foreach (var kv in layerCountByAnchor)
            sb.AppendLine($"    {kv.Key} : {kv.Value} 层");
        sb.AppendLine("按 笔刷[锚点] 汇总（Δ = 按地块类型的贴合偏差，0=完美贴合 / 正=偏高 / 负=偏低）：");
        foreach (var kv in prefabStat.OrderByDescending(x => x.Value.Key))
            sb.AppendLine($"    {kv.Key} : {kv.Value.Key} 层, Δ平均 {(kv.Value.Key > 0 ? kv.Value.Value / kv.Value.Key : 0f):+0.000;-0.000}");
        sb.AppendLine();
        sb.AppendLine("---- 明细 ----");
        foreach (var l in lines) sb.AppendLine(l);

        try
        {
            var dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "Temp");
            System.IO.Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, "SkinAnchorReport.txt");
            System.IO.File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[皮肤体检] 已写出报告：{file}\n" + sb.ToString().Substring(0, Mathf.Min(1200, sb.Length)));
        }
        catch (Exception e)
        {
            Debug.LogError("[皮肤体检] 写报告失败：" + e);
        }
    }

    /// <summary>
    /// 锚点迁移：把选中格子（选中 MapGrid 或其皮肤子物体）或全图的皮肤层 Anchor 统一成新语义。
    /// 两种模式：
    ///   1) 保持外观 —— 同时按差值改写 Offset.y（纯重定基，画面不动，仅让数据语义统一）；
    ///   2) 只改语义 —— 不改 Offset，画面整体位移（把老图从"地块中心"抬到"格子表面"）。
    /// </summary>
    [MenuItem("Tools/地图换皮/皮肤锚点迁移")]
    static void MigrateAnchors()
    {
        var selGrid = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponentInParent<MapGrid>() : null;
        var grids = selGrid != null ? new List<MapGrid> { selGrid } : CollectAllGrids();
        if (grids.Count == 0) { EditorUtility.DisplayDialog("皮肤锚点迁移", "场景里没有 MapGrid。", "好"); return; }

        var targets = grids
            .Select(g => new { g, d = g.GetComponent<GridSkinData>() })
            .Where(x => x.d != null && x.d.GetSkinChildren().Count > 0)
            .ToList();
        if (targets.Count == 0) { EditorUtility.DisplayDialog("皮肤锚点迁移", "选中范围内没有已换皮的格子。", "好"); return; }

        int choice = EditorUtility.DisplayDialogComplex("皮肤锚点迁移",
            $"范围：{(selGrid != null ? "选中格子 (" + selGrid.X + "," + selGrid.Y + ")" : "全图 " + targets.Count + " 格")}\n" +
            "目标锚点：TileSurface（格子可视表面 = 白膜顶面）\n\n" +
            "【保持外观】在改写 Anchor 的同时补偿 Offset.y，画面完全不动，只让数据语义统一（推荐先做）。\n" +
            "【只改语义】不改 Offset，皮肤会整体抬升到格子表面 —— 这才是修复\"皮肤下沉\"的那一步。",
            "保持外观", "取消", "只改语义");
        if (choice == 1) return;
        bool keepLook = choice == 0;

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        int changed = 0;
        float minDy = float.MaxValue, maxDy = float.MinValue;

        foreach (var t in targets)
        {
            var data = t.d;
            Undo.RecordObject(data, "皮肤锚点迁移");
            int layers = data.SkinLayerCount;
            for (int layer = 0; layer < layers; layer++)
            {
                var info = data.GetSkinInfoAt(layer);
                if (info == null) continue;
                if (info.Anchor == SkinAnchor.TileSurface) continue;

                float dy = data.GetAnchorRebaseDeltaY(info.Anchor, SkinAnchor.TileSurface);
                info.Anchor = SkinAnchor.TileSurface;
                if (keepLook) info.Offset.y += dy;
                changed++;
                if (dy < minDy) minDy = dy;
                if (dy > maxDy) maxDy = dy;
            }
            EditorUtility.SetDirty(data);
            data.ApplySkinTransform();
        }
        Undo.CollapseUndoOperations(group);

        if (Application.isPlaying) TrySyncToMapInfo();
        string msg = $"锚点迁移完成：{changed} 层 → TileSurface（{(keepLook ? "保持外观，Offset.y 补偿 " + minDy.ToString("+0.000;-0.000") + "~" + maxDy.ToString("+0.000;-0.000") : "视觉整体上移")}），可 Ctrl+Z 撤销。";
        Debug.Log("[皮肤锚点迁移] " + msg);
        EditorUtility.DisplayDialog("皮肤锚点迁移", msg, "好");
    }

    // ---------- 资源定位（编辑器侧：把未注册的 Prefab 自动加进 Addressables） ----------

    /// <summary>
    /// 解析 Prefab 的 Addressables 地址；未注册的资源自动加入 Default Local Group，
    /// 地址遵循项目惯例（资源路径去扩展名），保证战斗内 ResHelper.Instantiate 可按地址加载。
    /// </summary>
    static string ResolveAddress(string assetPath)
    {
        if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets")) return null;
        try
        {
            var settings = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null) return null;

            var guid = AssetDatabase.AssetPathToGUID(assetPath);
            var entry = settings.FindAssetEntry(guid);
            if (entry != null) return entry.address;

            var group = settings.groups.FirstOrDefault(g => g != null && g.Name == "Default Local Group")
                        ?? settings.DefaultGroup;
            if (group == null) return null;

            entry = settings.CreateOrMoveEntry(guid, group);
            entry.address = TileSkinCatalog.Current.Find(guid)?.address ?? System.IO.Path.ChangeExtension(assetPath, null);
            settings.SetDirty(
                UnityEditor.AddressableAssets.Settings.AddressableAssetSettings.ModificationEvent.EntryAdded,
                entry, true);
            QueueAddressableSave(); // 延迟合并保存：批量刷皮时不逐个全量 SaveAssets
            Debug.Log($"[SkinBrush] 已自动注册 Addressable：{assetPath} → 地址 {entry.address}");
            return entry.address;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[SkinBrush] 解析/注册 Addressables 地址失败（{assetPath}）：{e.Message}");
            return null;
        }
    }

    static bool _addressableSavePending;

    /// <summary>延迟合并保存 Addressables 设置：同一帧/同一笔内的多次注册只触发一次全量保存</summary>
    static void QueueAddressableSave()
    {
        if (_addressableSavePending) return;
        _addressableSavePending = true;
        EditorApplication.delayCall += () =>
        {
            _addressableSavePending = false;
            AssetDatabase.SaveAssets();
        };
    }

    // ---------- 清除 ----------


    // ---------- 尺寸修复与校验 ----------

    /// <summary>
    /// 按原始 Prefab 资产重新捕获每层皮肤的变换基准，修正历史数据导致的压缩/变形。
    /// grid 为 null 时处理全图。返回修复层数。
    /// </summary>
    public static int FixSkinBaseTransforms(MapGrid grid = null)
    {
        var grids = grid != null
            ? new[] { grid }
            : (MapManager.Instance != null
                ? MapManager.Instance.GetComponentsInChildren<MapGrid>()
                : UnityEngine.Object.FindObjectsOfType<MapGrid>());

        int fixedCount = 0;
        foreach (var g in grids)
        {
            if (g == null) continue;
            var data = g.GetComponent<GridSkinData>();
            if (data == null || data.GetSkinChildren().Count == 0) continue;

            Undo.RecordObject(data, "修复皮肤尺寸");
            var children = data.GetSkinChildren(); // 只取一次，避免每层重复遍历
            for (int layer = 0; layer < children.Count; layer++)
            {
                var info = data.GetSkinInfoAt(layer);
                if (info == null || string.IsNullOrEmpty(info.SkinName)) continue;

                var prefab = FindPrefab(info);
                if (prefab == null)
                {
                    Debug.LogWarning($"[SkinBrush] 修复尺寸跳过：找不到原始模型 {info.SkinName}（格子 {g.name} 第 {layer} 层）");
                    continue;
                }
                // 场景里的实际变换也要登记 Undo——只记 data 会出现"数据回滚了、场景没动"的假撤销
                Undo.RecordObject(children[layer].transform, "修复皮肤尺寸");
                // 资产根的局部变换即模型导入后的原始变换（含 FBX 单位换算结果）
                info.CaptureBaseTransform(prefab.transform);
                data.ApplySkinTransformAt(layer);
                data.RecomputeAutoFit(layer); // 基准变了，自动贴合需要跟着重算
                fixedCount++;
            }
            EditorUtility.SetDirty(data);
        }

        if (fixedCount > 0 && Application.isPlaying) TrySyncToMapInfo();
        return fixedCount;
    }

    /// <summary>
    /// 校验皮肤尺寸与原始模型是否一致：比较"皮肤在单位父级下的尺寸"与"原始模型尺寸 × 用户倍率"。
    /// 比值接近 1 说明未压缩/拉伸。返回可读的校验结果文本。
    /// </summary>
    public static string ValidateSkinSize(MapGrid grid, int layer)
    {
        if (grid == null) return "未选中格子";
        var data = grid.GetComponent<GridSkinData>();
        var children = data != null ? data.GetSkinChildren() : null;
        if (data == null || children == null || layer < 0 || layer >= children.Count)
            return "该格没有对应皮肤层";

        var info = data.GetSkinInfoAt(layer);
        var skin = children[layer];
        if (info == null || skin == null) return "该层皮肤数据异常";

        var prefab = FindPrefab(info);
        if (prefab == null) return $"找不到原始模型资源：{info.SkinName}";

        // 皮肤尺寸：世界尺寸 ÷ 父级累计缩放（剥离地图整体缩放的影响）
        Vector3 skinWorld = GetBoundsSize(skin);
        Vector3 parentLossy = skin.transform.parent != null ? skin.transform.parent.lossyScale : Vector3.one;
        Vector3 skinNormalized = new Vector3(
            Mathf.Abs(parentLossy.x) > 1e-6f ? skinWorld.x / Mathf.Abs(parentLossy.x) : skinWorld.x,
            Mathf.Abs(parentLossy.y) > 1e-6f ? skinWorld.y / Mathf.Abs(parentLossy.y) : skinWorld.y,
            Mathf.Abs(parentLossy.z) > 1e-6f ? skinWorld.z / Mathf.Abs(parentLossy.z) : skinWorld.z);

        // 原始模型尺寸（临时实例化后测量，立即销毁）
        var temp = UnityEngine.Object.Instantiate(prefab);
        temp.hideFlags = HideFlags.HideAndDontSave;
        Vector3 prefabSize = GetBoundsSize(temp);
        UnityEngine.Object.DestroyImmediate(temp);

        Vector3 mult = info.GetScaleMultiplier();
        Vector3 expected = Vector3.Scale(prefabSize, mult);
        Vector3 ratio = new Vector3(
            expected.x > 1e-6f ? skinNormalized.x / expected.x : 1,
            expected.y > 1e-6f ? skinNormalized.y / expected.y : 1,
            expected.z > 1e-6f ? skinNormalized.z / expected.z : 1);

        bool ok = Mathf.Abs(ratio.x - 1) < 0.02f && Mathf.Abs(ratio.y - 1) < 0.02f && Mathf.Abs(ratio.z - 1) < 0.02f;
        string verdict = ok ? "✅ 尺寸一致（未压缩/拉伸）" : "⚠️ 尺寸不一致，建议点“修复尺寸”";
        if (!info.BaseCaptured) verdict += "（该层未记录模型原始变换）";

        return $"{verdict}\n" +
               $"皮肤尺寸(单位父级) : {skinNormalized.x:F3}, {skinNormalized.y:F3}, {skinNormalized.z:F3}\n" +
               $"原始模型×倍率    : {expected.x:F3}, {expected.y:F3}, {expected.z:F3}\n" +
               $"比值(应≈1)       : {ratio.x:F3}, {ratio.y:F3}, {ratio.z:F3}";
    }

    static Vector3 GetBoundsSize(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return Vector3.zero;
        var b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return b.size;
    }

    // ---------- 存档修复 ----------

    /// <summary>
    /// 遍历 Database.Maps 中所有已存地图，为缺失 GUID / Addressables 地址的皮肤数据补全
    /// （含主皮肤与组合叠加层）。修复后需在地图编辑器中重新保存对应地图才能落盘。
    /// 返回修复条数；非运行状态返回 -1。
    /// </summary>
    public static int FixSavedMapSkins()
    {
        if (!Application.isPlaying) return -1;
        var maps = Database.Instance?.Maps;
        if (maps == null) return -1;

        int fixedCount = 0;
        foreach (var map in maps.Values)
        {
            if (map == null || map.GridInfos == null) continue;
            foreach (var gi in map.GridInfos)
            {
                if (gi == null) continue;
                if (RepairSkin(gi.Skin)) fixedCount++;
                if (gi.SkinExtras != null)
                    foreach (var ex in gi.SkinExtras)
                        if (RepairSkin(ex)) fixedCount++;
            }
        }
        return fixedCount;
    }

    static bool RepairSkin(SkinInfo skin)
    {
        if (skin == null || !skin.HasReference()) return false;
        if (CustomTileSkins.Reference(skin) != null || TileSkinCatalog.Current.Resolve(skin) != null)
            return TileSkinCatalog.Current.Bind(skin);
        if (!string.IsNullOrEmpty(skin.SkinAddress) && !string.IsNullOrEmpty(skin.SkinGuid)) return false;
        var prefab = FindPrefab(skin);
        if (prefab == null) return false;
        var path = AssetDatabase.GetAssetPath(prefab);
        skin.SkinGuid = AssetDatabase.AssetPathToGUID(path);
        skin.SkinAddress = ResolveAddress(path);
        TileSkinCatalog.Current.Bind(skin);
        return !string.IsNullOrEmpty(skin.SkinAddress);
    }

    static GameObject FindPrefab(SkinInfo skin)
    {
        var entry = TileSkinCatalog.Current.Resolve(skin);
        if (CustomTileSkins.Reference(skin) is string id) return CustomTileSkins.Template(id);
        if (entry != null) return AssetDatabase.LoadAssetAtPath<GameObject>(entry.path);
        // 优先按 GUID
        if (!string.IsNullOrEmpty(skin.SkinGuid))
        {
            var p = AssetDatabase.GUIDToAssetPath(skin.SkinGuid);
            if (!string.IsNullOrEmpty(p))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (prefab != null) return prefab;
            }
        }
        // 外部资源只允许唯一的精确短名匹配。
        if (string.IsNullOrEmpty(skin.SkinName)) return null;
        var matches = AssetDatabase.FindAssets("t:Prefab " + skin.SkinName)
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => System.IO.Path.GetFileNameWithoutExtension(p) == skin.SkinName).Take(2).ToArray();
        return matches.Length == 1 ? AssetDatabase.LoadAssetAtPath<GameObject>(matches[0]) : null;
    }

    /// <summary>
    /// 把场景中所有格子的皮肤状态（含叠加层）同步进运行中的地图编辑器 MapInfo.GridInfos。
    /// UI_MapBuilder 为 internal，通过反射访问；失败返回 false 并输出原因（不再静默）。
    /// </summary>
    public static bool TrySyncToMapInfo()
    {
        try
        {
            var uiType = Type.GetType("MapBuilderUI.UI_MapBuilder, Assembly-CSharp");
            if (uiType == null)
            {
                Debug.LogWarning("[SkinBrush] 同步失败：找不到 MapBuilderUI.UI_MapBuilder 类型");
                return false;
            }

            var inst = uiType.GetField("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (inst == null)
            {
                Debug.LogWarning("[SkinBrush] 同步失败：UI_MapBuilder.Instance 为空（地图编辑器未打开？）");
                return false;
            }

            var mapInfo = uiType.GetField("MapInfo", BindingFlags.Public | BindingFlags.Instance)?.GetValue(inst);
            if (mapInfo == null)
            {
                Debug.LogWarning("[SkinBrush] 同步失败：UI_MapBuilder.MapInfo 为空（尚未加载地图？）");
                return false;
            }

            var gridInfos = mapInfo.GetType().GetField("GridInfos")?.GetValue(mapInfo) as GridInfo[,];
            if (gridInfos == null)
            {
                Debug.LogWarning("[SkinBrush] 同步失败：MapInfo.GridInfos 为空（尚未进入地图编辑页？）");
                return false;
            }

            // 与 UI_MapBuilder 读取格子保持一致：只取激活格子（排除 Destroy 延迟销毁的僵尸格子）
            var mm = MapManager.Instance;
            var grids = mm != null
                ? mm.GetComponentsInChildren<MapGrid>()
                : UnityEngine.Object.FindObjectsOfType<MapGrid>();

            int n = GridSkinData.SyncSkinsToGridInfos(gridInfos, grids);
            Debug.Log($"[SkinBrush] 已同步 {n} 格皮肤数据到 MapInfo。");
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[SkinBrush] 同步皮肤数据到 MapInfo 异常：{e}");
            return false;
        }
    }
}
