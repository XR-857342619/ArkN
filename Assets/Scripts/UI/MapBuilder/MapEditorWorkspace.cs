using FairyGUI;
using UnityEngine;
using static MapBuilderUI.MapEditorStyle;

namespace MapBuilderUI
{
    partial class UI_MapBuilder
    {
        GComponent nameplate, operations, terrainTools, dock;
        GTextField pageName, mapTitle;
        GButton cameraToggle;
        Rect lastSafeArea;
        internal Rect WorkArea { get; private set; }
        internal Vector2 DockOrigin => dock.xy;
        static readonly string[] PageNames =
            { "地图设置", "地图编辑", "地图编辑", "路线编辑", "波次编辑", "装置编辑", "地形编辑" };

        void BuildWorkspaceVisuals()
        {
            // 子页内的相对定位、列表动画都在原设计坐标系中运行。
            foreach (var page in new GComponent[] { m_StartPage, m_PathPage, m_WavePage, m_MidPage })
            {
                page.relations.ClearAll();
                if (page == m_StartPage) Setup(m_StartPage);
                else StyleChildren(page);
            }
            AnchorEditors();
            foreach (var t in new[] { GetChild("n28"), m_PathPage.GetChild("n29"), m_MidPage.GetChild("n21") })
            {
                var hint = (GTextField)t;
                Type(hint, 29, Paper);
                hint.strokeColor = Green;
                hint.stroke = 2;
                hint.touchable = false;
            }
            GetChild("n28").relations.ClearAll();
            var setupBackdrop = (GGraph)GetChild("n20");
            Paint(setupBackdrop, Paper, false);
            setupBackdrop.AddRelation(this, RelationType.Size);

            nameplate = Card(this, 368, 46, Green, false);
            Rect(nameplate, 0, 0, 4, 46, Mint);
            pageName = Label(nameplate, "", 16, 0, 112, 46, 24, Paper);
            Rect(nameplate, 132, 13, 1, 20, Mint);
            mapTitle = Label(nameplate, "", 148, 0, 205, 46, 19, Pale);
            SetChildIndexBefore(nameplate, GetChildIndex(modalShield));

            operations = Card(this, 268, FeatureFlags.SkinBrush ? 331 : 267, Panel);
            SetChildIndexBefore(operations, GetChildIndex(m_DoPath));
            Label(operations, "编辑工具", 18, 8, 160, 46, 26, Ink, true);
            Label(operations, "01", 211, 10, 46, 42, 21, Quiet);
            Rect(operations, 18, 59, 232, 1, Rule);
            foreach (var b in new[] { m_DoPath, m_DoUnit, m_DoMidUnit, m_OpenSkinBrush })
            {
                if (b == null) continue;
                b.SetSize(232, 52);
                Button(b);
            }

            terrainTools = Card(this, 364, 403, Panel);
            SetChildIndexBefore(terrainTools, GetChildIndex(m_upgrid));
            Label(terrainTools, "地形工具", 18, 8, 220, 46, 26, Ink, true);
            Label(terrainTools, "02", 310, 10, 45, 42, 21, Quiet);
            Rect(terrainTools, 18, 59, 328, 1, Rule);
            Rect(terrainTools, 18, 204, 328, 1, Rule);
            foreach (var b in new[] { m_upgrid, m_downgrid, m_moveable, m_unmoveable })
            {
                b.relations.ClearAll();
                Button(b, 21);
            }
            m_X.group.relations.ClearAll();
            foreach (var child in GetChildren())
                if (child.group == m_X.group)
                {
                    if (child is GGraph graph) Paint(graph, Field);
                    else if (child is GTextInput input)
                    {
                        Type(input, 19, Green);
                        input.width = 112;
                        input.singleLine = true;
                        input.verticalAlign = VertAlignType.Middle;
                    }
                    else if (child is GTextField text) Type(text, 23, Green);
                }

            cameraToggle = (GButton)UIPackage.CreateObject("MapBuilderUI", "btn");
            cameraToggle.name = "cameraToggle";
            AddChildAt(cameraToggle, GetChildIndex(modalShield));
            cameraToggle.SetSize(138, 42);
            cameraToggle.onClick.Add(() => SetCameraEditing(!cameraEditing));
            Label(terrainTools, "中键拖动", 26, 321, 128, 27, 17, Quiet);
            Label(terrainTools, "滚轮缩放", 26, 349, 128, 27, 17, Quiet);
            SetCameraEditing(false);
            BuildLightingTools();

            dock = Card(this, 330, 68, Ink);
            SetChildIndexBefore(dock, GetChildIndex(m_exit));
            Button(m_exit, fill: Ink);
            Button(m_back, fill: Ink);
            Button(m_save, fill: Mint);
            Button(m_yes);
            Button(m_no);
            Paint((GGraph)GetChild("n43"), Paper);
            Rect(modalShield, 0, 0, width, height, new Color32(5, 21, 19, 140))
                .AddRelation(modalShield, RelationType.Size);
            // 保存反馈在面板上方、确认框下方。
            SetChildIndexBefore(GetChild("n40"), GetChildIndex(modalShield));
        }

        void SetCameraEditing(bool enabled)
        {
            cameraEditing = enabled;
            panning = false;
            cameraToggle.title = enabled ? "相机调整：开" : "相机调整：关";
            Button(cameraToggle, 19, enabled ? Green : Paper);
            foreach (var field in new[] { m_X, m_Y, m_Z })
            {
                field.editable = field.touchable = field.focusable = enabled;
                field.color = enabled ? Green : Quiet;
            }
            if (MapInfo != null) RefreshCameraFields();
        }

        // 横向只拉开两侧工具，列表、按钮和收起动画继续使用包内的设计尺寸。
        void AnchorEditors()
        {
            var path = m_PathPage;
            path.GetChild("n32").gearXY.positionsInPercent = false;
            path.m_PathPoints.gearXY.positionsInPercent = false;
            float leftInset = path.m_AddPath.x;
            float rightInset = path.width - path.m_DeletePoint.x - path.m_DeletePoint.width;
            foreach (var child in path.GetChildren())
            {
                if (child == path.m_Paths) continue; // 跟随左侧背景的收起动画
                child.relations.ClearFor(path);
                bool right = child.x > path.width / 2;
                if (child.name == "n29") child.AddRelation(path, RelationType.Center_Center);
                else if (right) child.AddRelation(path, RelationType.Right_Right);
                if (child is GButton) child.SetXY(child.x + (right ? rightInset : -leftInset), 14);
            }
            path.GetChild("n36").y = 80;

            foreach (var page in new GComponent[] { m_WavePage, m_MidPage })
            {
                page.GetChild("n17").relations.ClearFor(page);
                foreach (var child in page.GetChildren())
                {
                    if (child is GGroup) continue;
                    child.relations.ClearFor(page);
                    if (child == m_WavePage.m_perview)
                    {
                        child.SetXY(page.width - child.width, 10);
                        child.AddRelation(page, RelationType.Right_Right);
                    }
                    else if (child.name == "selectBack") child.AddRelation(page, RelationType.Width);
                    else if (child.group != null || child.name == "n21")
                        child.AddRelation(page, RelationType.Center_Center);
                    else if (child.name == "n19" || child is GList) child.x -= 8;
                    else if (child is GButton) child.x -= 19;
                }
            }
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();
            if (lastSafeArea != Screen.safeArea) LayoutWorkspace();
        }

        internal void LayoutWorkspace()
        {
            if (width <= 0 || height <= 0 || dock == null) return;
            lastSafeArea = Screen.safeArea;
            var safe = lastSafeArea;
            if (safe.width <= 0 || safe.height <= 0) safe = new Rect(0, 0, Screen.width, Screen.height);
            float sx = width / Mathf.Max(Screen.width, 1), sy = height / Mathf.Max(Screen.height, 1);
            var bounds = new Rect(safe.x * sx, (Screen.height - safe.yMax) * sy, safe.width * sx, safe.height * sy);
            const float inset = 38f;
            float center = bounds.center.x, mid = bounds.center.y;
            WorkArea = new Rect(bounds.x + inset, bounds.y + 90, bounds.width - 2 * inset, bounds.height - 200);
            bool skin = SkinBrushRuntime.IsVisible;
            bool home = HomePage && !skin;
            bool terrain = home && CurrentPage == EditorPage.TerrainHome;
            bool setup = CurrentPage == EditorPage.Setup;
            nameplate.visible = !setup;
            nameplate.SetXY(WorkArea.x, bounds.y + 22);
            pageName.text = PageNames[(int)CurrentPage];
            mapTitle.text = MapInfo?.MapName ?? "";
            GetChild("n28").SetXY(center - 152, WorkArea.y + 20);

            operations.visible = home;
            terrainTools.visible = lightingTools.visible = terrain;
            operations.SetXY(WorkArea.x, WorkArea.y);
            terrainTools.SetXY(WorkArea.xMax - terrainTools.width, WorkArea.y);
            if (terrain) LayoutLightingTools();
            m_DoPath.visible = m_DoUnit.visible = m_DoMidUnit.visible = home;
            m_DoPath.SetXY(operations.x + 18, operations.y + 76);
            m_DoUnit.SetXY(operations.x + 18, operations.y + 140);
            m_DoMidUnit.SetXY(operations.x + 18, operations.y + 204);
            m_upgrid.visible = m_downgrid.visible = m_moveable.visible = m_unmoveable.visible = terrain;
            m_X.group.visible = terrain;
            m_upgrid.SetXY(terrainTools.x + 18, terrainTools.y + 76);
            m_downgrid.SetXY(terrainTools.x + 190, terrainTools.y + 76);
            m_moveable.SetXY(terrainTools.x + 18, terrainTools.y + 139);
            m_unmoveable.SetXY(terrainTools.x + 190, terrainTools.y + 139);
            m_X.group.SetXY(terrainTools.x + 26, terrainTools.y + 220);
            // 笔刷也能移动地图相机，收起面板后仍可在右上角重新锁定。
            cameraToggle.visible = terrain || skin;
            if (skin) cameraToggle.SetXY(WorkArea.xMax - cameraToggle.width, nameplate.y);
            else cameraToggle.SetXY(terrainTools.x + 18, terrainTools.y + 268);

            float setupScale = Mathf.Min(bounds.width / 1920f, bounds.height / 1080f);
            m_StartPage.SetScale(setupScale, setupScale);
            m_StartPage.SetXY(center - 960 * setupScale, mid - 540 * setupScale);
            if (setup && setupScale > 0)
            {
                // 表单适配安全区，背景独立按整个窗口等比铺满，超出部分居中裁切。
                var background = m_StartPage.GetChild("n65");
                float cover = Mathf.Max(width / background.width, height / background.height);
                background.SetScale(cover / setupScale, cover / setupScale);
                background.SetXY(((width - background.width * cover) / 2 - m_StartPage.x) / setupScale,
                    ((height - background.height * cover) / 2 - m_StartPage.y) / setupScale);
            }

            float scale = Mathf.Min(WorkArea.width / 1920f, WorkArea.height / 1080f);
            foreach (var page in new GComponent[] { m_PathPage, m_WavePage, m_MidPage })
            {
                page.width = WorkArea.width / scale;
                page.SetScale(scale, scale);
                page.SetXY(WorkArea.x, WorkArea.y - (page == m_PathPage ? 14 : 10) * scale);
            }

            float w = skin ? 762 : HomePage || setup ? 340 : 172;
            float dockScale = setup ? setupScale : 1;
            dock.SetScale(dockScale, dockScale);
            m_exit.SetScale(dockScale, dockScale);
            m_save.SetScale(dockScale, dockScale);
            if (setup) dock.SetXY(m_StartPage.x + 20 * setupScale, m_StartPage.y + 988 * setupScale);
            else dock.SetXY(center - w / 2, bounds.yMax - 94);
            dock.SetSize(w, 68);
            for (int i = 0; i < dock.numChildren; i++) dock.GetChildAt(i).width = w;
            m_exit.SetXY(dock.x + 8 * dockScale, dock.y + 9 * dockScale);
            m_save.SetXY(dock.x + (w - 164) * dockScale, dock.y + 9 * dockScale);
            m_back.SetXY(dock.x + 8, dock.y + 9);
            if (m_OpenSkinBrush != null)
            {
                m_OpenSkinBrush.visible = FeatureFlags.SkinBrush && HomePage;
                m_OpenSkinBrush.title = skin ? "返回地编" : brushEntryTitle;
                m_OpenSkinBrush.SetSize(skin ? 156 : 232, skin ? 50 : 52);
                m_OpenSkinBrush.SetXY(skin ? dock.x + 164 : operations.x + 18,
                    skin ? dock.y + 9 : operations.y + 268);
            }
            float titleScale = 1;
            if (skin)
            {
                var brush = SkinBrushRuntime.Instance;
                brush.LayoutPanels();
                titleScale = brush.ModelLibraryWidth / nameplate.width;
            }
            nameplate.SetScale(titleScale, titleScale);
        }
    }
}