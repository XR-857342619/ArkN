using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using FairyGUI;

namespace MapBuilderUI
{
    partial class UI_MapBuilder : IGameUIView
    {
        public static UI_MapBuilder Instance;
        public MapInfo MapInfo;
        public string scene;

        partial void Init()
        {
            Instance = this;
            m_StartPage.m_MapPackageIndex.onChanged.Add(() =>
            {
                m_StartPage.m_quickLoad.items = m_StartPage.m_quickLoad.values = Database.Instance.GetMaps(m_StartPage.m_MapPackageIndex.value).ToArray();
            });
            m_exit.onClick.Add(() =>
            {
                LeaveWorkspace();
                lightingScene = null;
                UIManager.Instance.ChangeView<MainUI.UI_Main>(MainUI.UI_Main.URL);
                MapManager.Instance?.ShowPath(null);
                if (m_state.selectedIndex != 0)
                {
                    // === 修复场景卸载泄漏：原逻辑只卸 scene / "MapBuilder" 其中一个，
                    // 另一个连同它的方向光永远留在内存里；下次进图再叠一份光 → 越进越亮（过曝），
                    // 且本次 Play 会话内不可恢复。现在退出时把两者都卸干净。 ===
                    if (!string.IsNullOrEmpty(scene) && SceneManager.GetSceneByName(scene).isLoaded)
                        SceneManager.UnloadSceneAsync(scene);
                    if (SceneManager.GetSceneByName("MapBuilder").isLoaded)
                        SceneManager.UnloadSceneAsync("MapBuilder");
                }
                m_MidPage.Despawn();
            });
            m_back.onClick.Add(goMain);
            //m_DoPath.onClick.Add(() => { m_state.selectedIndex = 3; AstarPath.active.Scan(); m_PathPage.Fresh(); m_PathPage.FreshPoints(); });
            m_DoPath.onClick.Add(() => { m_state.selectedIndex = 3; m_PathPage.Fresh(); m_PathPage.FreshPoints(); });
            //m_DoUnit.onClick.Add(() => { m_state.selectedIndex = 4; AstarPath.active.Scan(); m_WavePage.Fresh(); });
            m_DoUnit.onClick.Add(() => { m_state.selectedIndex = 4; m_WavePage.Fresh(); });
            m_DoMidUnit.onClick.Add(() => { m_state.selectedIndex = 5; m_MidPage.Fresh(); });

            m_upgrid.onClick.Add(() => { m_state.selectedIndex = 6; MapManager.Instance.Brush(upper); });
            m_downgrid.onClick.Add(() => { m_state.selectedIndex = 6; MapManager.Instance.Brush(lower); });
            m_moveable.onClick.Add(() => { m_state.selectedIndex = 6; MapManager.Instance.Brush(canBuild); });
            m_unmoveable.onClick.Add(() => { m_state.selectedIndex = 6; MapManager.Instance.Brush(cantBuild); });

            BindCameraField(m_X, 0);
            BindCameraField(m_Y, 1);
            BindCameraField(m_Z, 2);

            m_StartPage.m_load.onClick.Add(() =>
            {
                var info = Database.Instance.GetMap(m_StartPage.m_SMapPackageIndex.text, m_StartPage.m_FileName.text);
                if (info != null)
                {
                    m_MidPage.Despawn();
                    MapInfo = info;
                    if (info.PathInfos == null) info.PathInfos = new List<PathInfo>();
                    if (info.UnitInfos == null) info.UnitInfos = new List<UnitInfo>();
                    if (info.WaveInfos == null) info.WaveInfos = new List<WaveInfo>();
                    else
                    {
                        foreach (var waveInfo in info.WaveInfos)
                        {
                            if (waveInfo.UnitId == null || waveInfo.sUnitId != null) continue;
                            waveInfo.sUnitId = Database.Instance.Get<UnitData>(waveInfo.UnitId.Value).Id;
                        }
                    }
                    if (info.UnitOvDatas == null) info.UnitOvDatas = new List<OverwriteUnitInfo>();
                    if (info.Contracts == null) info.Contracts = new List<string>();

                    //m_StartPage.m_SceneName.text = info.Scene;
                    m_StartPage.m_width.text = info.GridInfos.GetLength(0).ToString();
                    m_StartPage.m_height.text = info.GridInfos.GetLength(1).ToString();
                    m_StartPage.Fresh();
                }
            });
            m_StartPage.m_next.onClick.Add(async () => await OpenMapAsync());
            m_yes.onClick.Add(() => ovTcs.SetResult(true));
            m_no.onClick.Add(() => ovTcs.SetResult(false));

            m_save.onClick.Add(async () =>
            {
                try
                {
                    check();
                    // === 皮肤笔刷补丁：保存前强制把场景皮肤数据同步进 GridInfos ===
                    // （不依赖笔刷窗口的事件同步，保证"改完即存"一定落盘）
                    if (FeatureFlags.SkinBrush && MapInfo != null && MapInfo.GridInfos != null)
                    {
                        var mm = MapManager.Instance;
                        if (mm != null)
                            GridSkinData.SyncSkinsToGridInfos(MapInfo.GridInfos, mm.GetComponentsInChildren<MapGrid>());
                    }
                    if (SaveHelper.ExistFile(m_StartPage.m_SMapPackageIndex.text, "/Map/" + m_StartPage.m_SMapPackageIndex.text + "/" + m_StartPage.m_FileName.text))
                    {
                        var result = await ShowCancelWindow();
                        if (!result)
                        {
                            Debug.LogWarning($"[MapBuilder] 已取消覆盖「{m_StartPage.m_FileName.text}」，本次未保存");
                            return;
                        }
                    }
                    // 直接从设置页保存时场景尚未加载。旧图使用默认值，V1 保留主光并补齐补光。
                    var lighting = lightingScene != null
                        ? lightingScene.Capture(MapInfo.Lighting)
                        : MapLighting.UpgradeDefaults(MapInfo.Lighting);
                    var json = JsonHelper.ToJson(MapInfo.WithLighting(lighting));
                    SaveHelper.Save(json, m_StartPage.m_SMapPackageIndex.text, "/Map/" + m_StartPage.m_SMapPackageIndex.text + "/" + m_StartPage.m_FileName.text);
                    MapInfo.Lighting = lighting;
                    Database.Instance.Maps.Remove(m_StartPage.m_SMapPackageIndex.text+ ":" +m_StartPage.m_FileName.text);
                    Database.Instance.Maps.Add(m_StartPage.m_SMapPackageIndex.text + ":" + m_StartPage.m_FileName.text, MapInfo);
                    m_saveSuccess.Play();
                    Debug.Log($"[MapBuilder] 地图已保存：{m_StartPage.m_SMapPackageIndex.text}/{m_StartPage.m_FileName.text}.txt（{json.Length / 1024} KB）");
                }
                catch (Exception e)
                {
                    // async 回调异常不会弹窗，必须显式报出来：此前 check() 越界/文件被占用都表现为"点了保存没反应"
                    Debug.LogError($"[MapBuilder] 保存失败：{e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                }
            });
            m_StartPage.m_quickLoad.onChanged.Add(() =>
            {
                m_StartPage.m_FileName.text = m_StartPage.m_quickLoad.text;
                m_StartPage.m_load.onClick.Call();
            });

            InitWorkspace();
        }

        MainUI.UI_Loading mapLoading;
        bool openingMap;

        // 加载页作为当前地编的全屏遮罩。ChangeView 切回地编会再次执行 Enter，重置地图和表单。
        void ShowMapLoading()
        {
            GRoot.inst.HidePopup();
            Stage.inst.focus = null;
            if (mapLoading == null)
            {
                mapLoading = MainUI.UI_Loading.CreateInstance();
                mapLoading.opaque = true;
                mapLoading.SetSize(width, height);
                mapLoading.AddRelation(this, RelationType.Size);
                mapLoading.m_name.autoSize = AutoSizeType.Shrink;
                mapLoading.m_name.singleLine = true;
                mapLoading.m_name.width = width * 0.8f;
                mapLoading.m_name.AddRelation(mapLoading, RelationType.Width, true);
                AddChild(mapLoading);
            }
            mapLoading.m_name.text = string.IsNullOrWhiteSpace(MapInfo.MapName)
                ? m_StartPage.m_FileName.text : MapInfo.MapName;
            mapLoading.SetProgress(0f, "正在准备地图编辑器…");
            mapLoading.visible = true;
        }

        // 从 FairyGUI 点击回调直接 Task.Yield 仍可能在本帧继续，先让加载页完整绘制一帧。
        static async Task NextMapFrame()
        {
            int current = Time.frameCount;
            do { await Task.Yield(); } while (Time.frameCount == current);
        }

        async Task OpenMapAsync()
        {
            if (openingMap || CurrentPage != EditorPage.Setup) return;
            int w = 0, h = 0;
            bool createGrid = MapInfo.GridInfos == null;
            if (createGrid && (!int.TryParse(m_StartPage.m_width.text, out w) || w <= 0 ||
                               !int.TryParse(m_StartPage.m_height.text, out h) || h <= 0 ||
                               (long)w * h > int.MaxValue))
            {
                TipManager.Instance.ShowTip("请填写有效的地图宽度和高度");
                return;
            }

            openingMap = true;
            var previousScene = SceneManager.GetActiveScene();
            var oldCameraPos = MapInfo.CameraPos;
            Scene builderScene = default;
            try
            {
                ShowMapLoading();
                await NextMapFrame();
                if (createGrid)
                {
                    MapInfo.GridInfos = new GridInfo[w, h];
                    MapInfo.CameraPos = new Vector3((w - 1) / 2f, 0.7f * w, -4.5f + (h - 1) / 3f);
                    for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                        MapInfo.GridInfos[x, y] = new GridInfo { X = x, Y = y, CanBuildUnit = true, CanMove = true };
                }

                if (FeatureFlags.SkinBrush)
                {
                    mapLoading.SetProgress(0.03f, "正在检查地块皮肤…");
                    await SkinResourcePreloader.PrepareAsync(MapInfo, (done, total, _) =>
                    {
                        if (total > 0)
                            mapLoading.SetProgress(0.03f + 0.42f * done / total, $"正在预载地块皮肤（{done}/{total}）");
                    });
                }

                mapLoading.SetProgress(0.45f, "正在加载地图场景…");
                var operation = SceneManager.LoadSceneAsync("MapBuilder", LoadSceneMode.Additive);
                while (!operation.isDone)
                {
                    mapLoading.SetProgress(0.45f + 0.20f * operation.progress);
                    await Task.Yield();
                }
                builderScene = SceneManager.GetSceneByName("MapBuilder");
                var manager = MapManager.Instance;
                if (!SceneManager.SetActiveScene(builderScene) || manager == null || manager.gameObject.scene != builderScene)
                    throw new InvalidOperationException("地图场景未正确初始化");

                Camera.main.transform.position = MapInfo.CameraPos;
                RefreshCameraFields();
                lightingScene = new MapLightingScene(builderScene);
                lightingScene.Apply(MapInfo.Lighting);
                editingFill = false;
                mainHueSat = fillHueSat = Vector2.zero;

                mapLoading.SetProgress(0.65f, "正在生成地形…");
                await NextMapFrame();
                await manager.BuildAsync(MapInfo.GridInfos, (done, total) =>
                    mapLoading.SetProgress(0.65f + 0.29f * done / total, $"正在生成地块（{done}/{total}）"));
                mapLoading.SetProgress(0.95f, "正在放置地图装置…");
                await NextMapFrame();
                await m_MidPage.LoadPointsAsync((done, total) =>
                    mapLoading.SetProgress(0.95f + 0.04f * done / total, $"正在放置地图装置（{done}/{total}）"));
                ShowEditorHome();
                mapLoading.SetProgress(1f, "地图加载完成");
                await NextMapFrame();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                lightingScene = null;
                m_MidPage.Despawn();
                if (createGrid)
                {
                    MapInfo.GridInfos = null;
                    MapInfo.CameraPos = oldCameraPos;
                }
                m_state.selectedIndex = (int)EditorPage.Setup;
                if (previousScene.isLoaded) SceneManager.SetActiveScene(previousScene);
                if (builderScene.IsValid() && builderScene.isLoaded)
                {
                    var unload = SceneManager.UnloadSceneAsync(builderScene);
                    while (unload != null && !unload.isDone) await Task.Yield();
                }
                TipManager.Instance.ShowTip("地图加载失败，已返回地图设置，请检查地图与资源后重试");
            }
            finally
            {
                if (mapLoading != null) mapLoading.visible = false;
                openingMap = false;
                if (FeatureFlags.SkinBrush) SkinResourcePreloader.ReleaseAll();
            }
        }

        // 与 MapBuilder.xml 的 state 索引一致。皮肤编辑复用主页的相机和保存逻辑。
        enum EditorPage { Setup, Home, TerrainHome, Path, Wave, Device, TerrainBrush }
        EditorPage CurrentPage => (EditorPage)m_state.selectedIndex;
        bool HomePage => CurrentPage == EditorPage.Home || CurrentPage == EditorPage.TerrainHome;
        bool WorkspaceActive => !openingMap && visible && onStage && m_sure2.selectedIndex == 0;
        bool painting, panning, cameraEditing;
        Vector3 panAnchor;
        GComponent modalShield;
        string brushEntryTitle;

        void InitWorkspace()
        {
            // 子页只拦截实际控件。空白处仍可选取路线点和装置格。
            m_PathPage.opaque = m_MidPage.opaque = false;
            // 将确认框置于所有编辑工具上方，遮罩覆盖超宽屏两端。
            int first = GetChildIndex(m_yes);
            while (first > 0 && GetChildAt(first - 1).group == m_yes.group) first--;
            modalShield = new GComponent { opaque = true, visible = false };
            AddChildAt(modalShield, first);
            modalShield.SetSize(width, height);
            modalShield.AddRelation(this, RelationType.Size);
            m_sure2.onChanged.Add(() =>
            {
                modalShield.visible = m_sure2.selectedIndex != 0;
                StopGesture();
            });
            BuildWorkspaceVisuals();
            m_state.onChanged.Add(() =>
            {
                LeaveWorkspace();
                LayoutWorkspace();
            });
            if (m_OpenSkinBrush != null)
            {
                brushEntryTitle = m_OpenSkinBrush.title;
                SetChildIndexBefore(m_OpenSkinBrush, GetChildIndex(modalShield));
                m_OpenSkinBrush.onClick.Add(() => SkinBrushRuntime.ToggleVisible());
            }
            if (FeatureFlags.SkinBrush) SkinBrushRuntime.Install(this);
            onSizeChanged.Add(LayoutWorkspace);
            LayoutWorkspace();
        }

        internal void MountBrush(GComponent panel)
        {
            AddChildAt(panel, GetChildIndex(modalShield));
        }

        internal bool CanOpenBrush => FeatureFlags.SkinBrush && WorkspaceActive && HomePage
            && MapManager.Instance != null && MapInfo?.GridInfos != null;

        void StopGesture()
        {
            painting = panning = false;
            SkinBrushRuntime.Instance?.EndStrokeBatch();
        }

        void LeaveWorkspace()
        {
            StopGesture();
            if (cameraEditing) SetCameraEditing(false);
            SkinBrushRuntime.SetVisible(false);
            var manager = MapManager.Instance;
            if (manager == null) return;
            manager.EndBrush();
            manager.FinishSelection(null);
        }

        TaskCompletionSource<bool> ovTcs;
        async Task<bool> ShowCancelWindow()
        {
            m_sure2.selectedIndex = 1;
            m_mapName2.text = m_StartPage.m_FileName.text;
            ovTcs = new TaskCompletionSource<bool>();
            var result = await ovTcs.Task;
            m_sure2.selectedIndex = 0;
            return result;
        }

        void BindCameraField(GTextInput field, int axis)
        {
            field.onChanged.Add(() =>
            {
                if (!cameraEditing || !WorkspaceActive || CurrentPage != EditorPage.TerrainHome ||
                    SkinBrushRuntime.IsVisible || MapInfo == null) return;
                // 输入负号或清空重填时，暂时保留上一个有效坐标。
                if (!float.TryParse(field.text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.CurrentCulture, out float value) ||
                    float.IsNaN(value) || float.IsInfinity(value)) return;
                var camera = Camera.main;
                if (camera == null) return;
                MapInfo.CameraPos[axis] = value;
                camera.transform.position = MapInfo.CameraPos;
            });
            field.onFocusOut.Add(() =>
            {
                if (MapInfo != null) field.text = MapInfo.CameraPos[axis].ToString();
            });
        }

        void RefreshCameraFields()
        {
            m_X.text = MapInfo.CameraPos.x.ToString();
            m_Y.text = MapInfo.CameraPos.y.ToString();
            m_Z.text = MapInfo.CameraPos.z.ToString();
        }

        // 地图相机为透视投影。拖动和缩放均以鼠标下的地面点为锚点，不随帧率变化。
        void UpdateCameraInput(Vector2 pointer, bool middleDown, bool middleHeld, float wheel)
        {
            if (!middleHeld || !cameraEditing) panning = false;
            if (!cameraEditing || MapInfo == null || (!middleDown && !panning && wheel == 0)) return;

            var camera = Camera.main;
            if (camera == null) return;
            var ray = camera.ScreenPointToRay(pointer);
            var ground = new Plane(Vector3.up, Vector3.zero);
            if (!ground.Raycast(ray, out float distance)) return;
            var hit = ray.GetPoint(distance);
            if (middleDown)
            {
                panAnchor = hit;
                panning = true;
            }

            var position = camera.transform.position;
            if (panning) position += Vector3.ProjectOnPlane(panAnchor - hit, Vector3.up);
            if (wheel != 0 && position.y > 0)
            {
                // 每格滚轮拉近约 12%，反向滚动按相同比例还原。
                float height = Mathf.Clamp(position.y * Mathf.Pow(0.88f, wheel),
                    camera.nearClipPlane * 2, camera.farClipPlane * 0.5f);
                var anchor = panning ? panAnchor : hit;
                position = anchor + (position - anchor) * (height / position.y);
            }
            if (position == camera.transform.position) return;
            camera.transform.position = MapInfo.CameraPos = position;
            RefreshCameraFields();
        }

        // 场景输入只有一个分发入口。整次拖动必须从地图开始，跨进 UI 后结束。
        internal void UpdateWorkspace(MapManager manager)
        {
            if (!WorkspaceActive || CurrentPage == EditorPage.Setup || Input.touchCount > 1)
            {
                StopGesture();
                return;
            }
            if (FeatureFlags.SkinBrush && HomePage && !(Stage.inst.focus is InputTextField))
            {
                if (Input.GetKeyDown(KeyCode.T)) SkinBrushRuntime.ToggleVisible();
                else if (Input.GetKeyDown(KeyCode.Escape)) SkinBrushRuntime.SetVisible(false);
            }

            bool skin = SkinBrushRuntime.IsVisible;
            if (Stage.isTouchOnUI || SkinBrushRuntime.IsPointerOverBrushUI())
            {
                StopGesture();
                return;
            }

            if (CurrentPage == EditorPage.TerrainHome || skin)
                UpdateCameraInput(Input.mousePosition, Input.GetMouseButtonDown(2),
                    Input.GetMouseButton(2), Input.mouseScrollDelta.y);

            if (!Input.GetMouseButton(0) || panning)
            {
                if (painting) SkinBrushRuntime.Instance?.EndStrokeBatch();
                painting = false;
                return;
            }
            bool down = Input.GetMouseButtonDown(0);
            if (down) painting = skin || CurrentPage == EditorPage.TerrainBrush
                || CurrentPage == EditorPage.Path || CurrentPage == EditorPage.Device;
            if (!painting) return;
            if (skin) SkinBrushRuntime.Instance.ApplySceneInput(down);
            else if (CurrentPage == EditorPage.TerrainBrush) manager.ApplyGridInput(false);
            else if (down && (CurrentPage == EditorPage.Path || CurrentPage == EditorPage.Device))
                manager.ApplyGridInput(true);
        }

        public void Enter()
        {
            LeaveWorkspace();
            lightingScene = null;
            SkinBrushRuntime.Instance?.ResetMap();
            scene = "";
            MapInfo = new MapInfo()
            {
                Contracts = new List<string>(),
                Description = "挑战xxxx",
                MapName = "地图名",
                InitCost = 10,
                InitHp = 3,
                MaxBuildCount = 9,
                MaxCost = 99,
                PathInfos = new List<PathInfo>(),
                UnitInfos = new List<UnitInfo>(),
                WaveInfos = new List<WaveInfo>(),
                UnitOvDatas = new List<OverwriteUnitInfo>(),
            };
            m_state.selectedIndex = 0;
            LayoutWorkspace();
            m_StartPage.Fresh();
            m_StartPage.m_SMapPackageIndex.items = m_StartPage.m_SMapPackageIndex.values = Database.Instance.GetMapPackages().ToArray();
            m_StartPage.m_MapPackageIndex.items = m_StartPage.m_MapPackageIndex.values = Database.Instance.GetMapPackages().ToArray();
            m_StartPage.m_quickLoad.items = m_StartPage.m_quickLoad.values = Database.Instance.GetMaps("Main").ToArray();
        }

        void check()
        {
            foreach (var waveInfo in MapInfo.WaveInfos)
            {
                if (!MapInfo.PathInfos.Any(x=>x.Name== waveInfo.Path))
                {
                    // 空路径表时取 [0] 会越界 → 整个保存流程在写盘前崩掉（表现为"点保存无效"）
                    if (MapInfo.PathInfos.Count == 0)
                    {
                        Debug.LogWarning("[MapBuilder] check 跳过：地图有波次但没有任何路径，波次路径引用未修正");
                        break;
                    }
                    waveInfo.Path = MapInfo.PathInfos[0].Name;
                }
            }
        }

        void goMain()
        {
            // === v3.5 皮肤防复活：撤销/笔刷窗口关闭等场景下 OnUndoRedo 的 MapInfo 重同步
            // 可能没跑（undoRedoPerformed 订阅随窗口 OnDisable 注销），MapInfo 里残留已撤销
            // 的皮肤 → 不保存直接进战斗时 ApplySkins 照残留数据重建 = "撤销物显现"。
            // 离开造图页前以场景为唯一真值强制重同步一次。 ===
            if (FeatureFlags.SkinBrush && Application.isPlaying && MapInfo != null && MapInfo.GridInfos != null)
            {
                var mmSync = MapManager.Instance;
                if (mmSync != null)
                    GridSkinData.SyncSkinsToGridInfos(MapInfo.GridInfos, mmSync.GetComponentsInChildren<MapGrid>());
            }
            ShowEditorHome();
        }

        // 首次进图刚从存档还原，无须再把全部皮肤逐格写回存档。
        void ShowEditorHome()
        {
            m_PathPage.NowPoints = null;
            m_PathPage.NowSelect = null;
            if (string.IsNullOrEmpty(scene))
            {
                m_state.selectedIndex = 2;
            }
            else
            {
                m_state.selectedIndex = 1;
            }
        }

        void upper(MapGrid mapGrid)
        {
            if (!mapGrid.FarAttackGrid)
            {
                mapGrid.FarAttackGrid = true;
                MapInfo.GridInfos[mapGrid.X, mapGrid.Y].FarAttack = true;
                mapGrid.AutoBuild();
            }
        }
        void lower(MapGrid mapGrid)
        {
            if (mapGrid.FarAttackGrid)
            {
                mapGrid.FarAttackGrid = false;
                MapInfo.GridInfos[mapGrid.X, mapGrid.Y].FarAttack = false;
                mapGrid.AutoBuild();
            }
        }
        void cantBuild(MapGrid mapGrid)
        {
            if (mapGrid.CanBuildUnit)
            {
                mapGrid.CanBuildUnit = false;
                MapInfo.GridInfos[mapGrid.X, mapGrid.Y].CanBuildUnit = false;
                mapGrid.AutoBuild();
            }
        }
        void canBuild(MapGrid mapGrid)
        {
            if (!mapGrid.CanBuildUnit)
            {
                mapGrid.CanBuildUnit = true;
                MapInfo.GridInfos[mapGrid.X, mapGrid.Y].CanBuildUnit = true;
                mapGrid.AutoBuild();
            }
        }

    }
}
