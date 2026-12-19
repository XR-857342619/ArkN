using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace MapBuilderUI
{
    partial class UI_MidPage
    {
        public MapInfo MapInfo => (parent as UI_MapBuilder).MapInfo;
        public UnitInfo NowSelect;
        TaskCompletionSource<string> tcs;

        partial void Init()
        {
            m_selectBack.onClick.Add(() => { tcs.TrySetCanceled(); m_selectEnemy.selectedIndex = 0; });
            m_filterName.onFocusOut.Add(filterList);
            m_AddWave.onClick.Add(addUnit);
            m_DeleteWave.onClick.Add(() =>
            {
                if (NowSelect == null) return;
                MapInfo.UnitInfos.Remove(NowSelect);
                Fresh();
            });
            m_unitList.onClickItem.Add((x) =>
            {
                var unitUI = x.data as UI_MidInfo;
                NowSelect = unitUI.UnitInfo;
            });
            m_filterList.onClickItem.Add((x) =>
            {
                var enemyUI = x.data as UI_MidUnitInfo;
                tcs.TrySetResult(enemyUI.UnitData.Id);
            });
            m_Hide_2.onClick.Add(() =>
            {
                m_Hide.selectedIndex = m_Hide.selectedIndex == 0 ? 1 : 0;
            });
        }

        public void Fresh()
        {
            m_unitList.RemoveChildrenToPool();
            foreach (var unitInfo in MapInfo.UnitInfos)
            {
                if (unitInfo == null) continue;
                var unitInfoUI = m_unitList.AddItemFromPool() as UI_MidInfo;
                unitInfoUI.SetInfo(unitInfo);
                unitInfoUI.selected = NowSelect == unitInfo;
            }
        }

        public async Task<string> Choose()
        {
            m_selectEnemy.selectedIndex = 1;
            filterList();
            tcs = new TaskCompletionSource<string>();
            var result = await tcs.Task;
            m_selectEnemy.selectedIndex = 0;
            return result;
        }
        void filterList()
        {
            var list = Database.Instance.GetAll<UnitData>().Where(x => x.Type == "中立单位");
            list = list.Where(x => x.Name == null || x.Name.Contains(m_filterName.text));
            m_filterList.RemoveChildrenToPool();
            foreach (var unitData in list)
            {
                var enemyInfoUI = m_filterList.AddItemFromPool() as UI_MidUnitInfo;
                enemyInfoUI.SetInfo(unitData);
            }
        }

        async void addUnit()
        {
            m_Hide.selectedIndex = 2;
            var grid = await MapManager.Instance.SelectGrid();
            if (grid == null) { m_Hide.selectedIndex = 0; return; }
            MapInfo.UnitInfos.Add(new UnitInfo()
            {
                X=grid.X,
                Y=grid.Y,                
            });
            Fresh();
            m_Hide.selectedIndex = 0;
        }

        List<Transform> Points = new List<Transform>();
        Pool<Transform> p = new Pool<Transform>();

        public void Despawn()
        {
            foreach (var t in Points)
            {
                this.p.Despawn(t);
            }
            Points.Clear();
        }
        // 首次进图按需异步取模型，同一型号只加载一次。编辑过程中的单次刷新保持同步。
        public async Task LoadPointsAsync(Action<int, int> progress)
        {
            Despawn();
            var units = MapInfo.UnitInfos;
            if (units == null || units.Count == 0) return;
            var models = new Dictionary<string, GameObject>();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < units.Count; i++)
            {
                var info = units[i];
                if (TryPoint(info, out var path, out var device))
                {
                    if (!models.TryGetValue(path, out var model))
                    {
                        try { model = await ResHelper.GetAssetAsync<GameObject>(path); }
                        catch (Exception ex) { Debug.LogWarning($"[地图装置] 无法预览 {info.UnitId} ({path}) {ex.Message}"); }
                        models.Add(path, model);
                    }
                    if (model != null) SpawnPoint(info, device, model.transform);
                }
                progress?.Invoke(i + 1, units.Count);
                if (timer.ElapsedMilliseconds >= 5 && i + 1 < units.Count)
                {
                    await Task.Yield();
                    timer.Restart();
                }
            }
        }

        public void UpdatePoints()
        {
            Despawn();
            if (MapInfo.UnitInfos == null) return;
            foreach (var info in MapInfo.UnitInfos)
            {
                if (!TryPoint(info, out var path, out var device)) continue;
                var model = ResHelper.GetAsset<GameObject>(path);
                if (model != null) SpawnPoint(info, device, model.transform);
            }
        }

        // 旧地图将部分装饰模型记作单位。只解析预览，不改写 UnitInfo 或添加战斗配置。
        public static string LegacyDecoration(string id)
        {
            var key = id == "危朽" ? "trap_decor_001" : id == "崩解" ? "trap_decor_002" : null;
            return key == null ? null : TileSkinCatalog.Current.Find(key)?.address;
        }

        static bool TryPoint(UnitInfo info, out string path, out bool device)
        {
            path = null;
            device = true;
            if (string.IsNullOrEmpty(info?.UnitId)) return false;
            if (Database.Instance.TryGet<UnitData>(info.UnitId, out var data) && !string.IsNullOrEmpty(data.Model))
            {
                path = PathHelper.UnitPath + data.Model;
                device = data.Type == "中立单位";
                return true;
            }
            path = LegacyDecoration(info.UnitId);
            if (!string.IsNullOrEmpty(path)) return true;
            Debug.LogWarning($"[地图装置] 未找到 {info.UnitId} 的模型，保留记录并跳过预览 ({info.X},{info.Y})");
            return false;
        }

        void SpawnPoint(UnitInfo info, bool device, Transform model)
        {
            var grids = MapManager.Instance.Grids;
            if (grids == null || info.X < 0 || info.Y < 0 || info.X >= grids.GetLength(0) ||
                info.Y >= grids.GetLength(1) || grids[info.X, info.Y] == null) return;
            var position = grids[info.X, info.Y].transform.position;
            var point = p.Spawn(model, position);
            Points.Add(point);
            GameObject.Destroy(point.GetComponent<UnitModel>());
            if (device) SpineOverlayCameraUtil.ApplyDevice(point.gameObject);
            point.eulerAngles = new Vector3(0, Vector2.SignedAngle(info.Direction, Vector2.right), 0);
        }
    }
}
