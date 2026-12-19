# 10 潜在Bug清单与修复记录

> 文档同步版本：**v1.7.8**（2026-10-30）。Unity 2021.3.39f1。
> 本文保留 B 系列潜在 Bug 与历史修复索引；具体修复代码以当前实现为准。

> 本文档内容从 `09-代码问题清单.md` 中拆分而来，集中存放 **潜在 Bug（B 系列）** 清单及二次审查修复记录。
> 性能问题与可优化项仍保留在 [09-代码问题清单.md](09-代码问题清单.md)。

## 一、潜在 Bug

### B1. `Battle.Init` 未校验 `Team/UnitSkill` 空值与长度
- **位置**：`Assets/Scripts/Core/Battle.cs:115-125, 195-201`
- **描述**：`battleConfig.Team == null` 时，115 行的 `if` 跳过编队创建，但 195 行仍然 `foreach (var unit in battleConfig.Team.Cards)`，直接 `NullReferenceException`。即使 `Team` 非空，`battleConfig.Team.UnitSkill[i]` 也假定 `UnitSkill` 与 `Cards` 等长，不一致时索引越界。
- **解决方案**：
  1. 在 `Init` 开头统一校验 `battleConfig.Team` 与 `UnitSkill` 非空，空则跳过编队相关逻辑；
  2. 遍历技能时用 `i < UnitSkill.Count` 保护，或对缺失技能给默认值 0；
  3. 长度不一致时 `TipManager` 提示并截断。

### B2. `BattleManager.StartBattle` 同样直接遍历 `battleConfig.Team.Cards`
- **位置**：`Assets/Scripts/Core/View/BattleManager.cs:93-97`
- **描述**：Dungeon/肉鸽或预览模式传入的 `BattleInput` 可能只填 `Dungeon`/`MapInfo` 而 `Team` 为 null，此处直接 `battleConfig.Team.Cards.Count` 和 `battleConfig.Team.UnitSkill[i]` 会空引用。
- **解决方案**：
  1. 先判断 `if (battleConfig.Team != null)` 再预加载编队资源；
  2. 提取 `Team` 预加载为独立方法，Dungeon 模式预加载 `Dungeon.Cards`。

### B3. `Unit.Init` 回写共享配置 `UnitData.Skills`，全局技能被重复追加
- **位置**：`Assets/Scripts/Core/Unit/Unit.cs:188-194`
- **描述**：`UnitData` 是 `Database` 中所有单位共享的配置对象。`Init` 将 `UnitData.Skills` 转成局部 list、追加 `Database.globalSkills` 后又写回 `UnitData.Skills`。同一配置创建多个单位（或多波同名敌人）时，全局技能会反复叠加，配置被污染，后续单位技能列表越来越长。
- **解决方案**：
  1. 仅使用局部 `List<int> skillsList` 合并，不回写 `UnitData.Skills`；
  2. 全局技能在 `LearnSkill` 或 `Database` 层统一追加，并保证幂等；
  3. 如确需写回，先判重/深拷贝。

### B4. `Unit.Trigger` 元素爆发条件恒真，元素匹配分支永不执行
- **位置**：`Assets/Scripts/Core/Unit/Unit.cs:534-542`
- **描述**：`if (skill.SkillData.Trigger != 元素爆发 || skill.SkillData.Trigger != 自身元素爆发)` 对任意触发类型恒为 true，因此元素爆发技能总是直接 `skill.Start()`，else 中按 `ElementType` 匹配的校验被跳过。
- **解决方案**：
  1. 将 `||` 改为 `&&`；
  2. 重写为 `if (trigger 不是元素爆发且不是自身元素爆发) Start() else { 匹配校验 }`；
  3. 为元素爆发分支补充日志或单测。

### B5. `Unit.GainChild` 对已初始化单位重复调用 `Init`
- **位置**：`Assets/Scripts/Core/Unit/Unit.cs:1176-1184`（关联 `Core/Battle.cs:388-403`）
- **描述**：`Battle.CreatePlayerUnit(id)` 内部已经调用 `unit.Init()`；`GainChild` 中 1181 行再次 `unit.Init()`，会重复创建模型、重复学习技能/全局技能、重复挂接表现，第一个模型 GameObject 泄漏。
- **解决方案**：
  1. 删除 `GainChild` 中的 `unit.Init()`；
  2. 或为 `CreatePlayerUnit` 增加 `initImmediately` 参数；
  3. 在 `Unit.Init` 中增加重复初始化保护（`if (initialized) return`）。

### B6. `Buff抵挡.Init` 在遍历 `Unit.Buffs` 时调用 `buff.Finish()` 修改集合
- **位置**：`Assets/Scripts/Core/Buff/Types/Buff抵挡.cs:14-21`
- **描述**：`foreach (Buff buff in Unit.Buffs)` 中调用 `buff.Finish()`，而 `Finish` 会触发 `Unit.RemoveBuff` 从 `Unit.Buffs` 移除当前元素，导致 `InvalidOperationException` 或漏遍历。
- **解决方案**：
  1. 遍历 `Unit.Buffs.ToArray()` 副本；
  2. 先收集要结束的 buff，循环后再统一 `Finish`；
  3. 使用倒序 `for` 遍历。

### B7. `Bullet.AddBuff` 未设置 `newBuff.Bullet`，子弹数值 Buff 空引用
- **位置**：`Assets/Scripts/Core/Bullet/Bullet.cs:102-136`（关联 `Core/Buff/Types/数值变化/数值变化.cs:43-57`）
- **描述**：`Bullet.AddBuff` 设置 `Index/Id/Skill/LastTime`，但没有像 `Unit.AddBuff` 那样给 `newBuff.Bullet = this`（130 行是注释）。`数值变化` 类 Buff 的 `ApplyToBullet` 直接访问 `Bullet.GetType()`/`Bullet.BulletData`，给子弹挂数值 Buff 会 `NullReferenceException`。
- **解决方案**：
  1. 在 `newBuff.Init()` 前设置 `newBuff.Bullet = this`；
  2. 在 Buff 基类宿主字段未赋值时回退为 `Skill?.Unit` 并打日志；
  3. 给 `Bullet.AddBuff` 补上与 `Unit.AddBuff` 相同的宿主初始化。

### B8. `DynamicTargetSelector.FilterTargets` 筛选结果被丢弃
- **位置**：`Assets/Scripts/Core/Skill/DynamicTargetSelector.cs:100-126`
- **描述**：循环中每次把 `orderedQuery` 赋值为 `targets.Where(keySelector)`（覆盖前一个筛选器），最终又返回 `filteredUnits.ToList()`（原始 `targets`），所有筛选条件都不生效。
- **解决方案**：
  1. 改为 `filteredUnits = filteredUnits.Where(keySelector)`，最后 `filteredUnits.ToList()` 返回；
  2. 删除未使用的 `orderedQuery`；
  3. 增加多筛选器组合的单元测试。

### B9. `干员.CheckBlock` 阻挡位置修正两个分支都错误
- **位置**：`Assets/Scripts/Core/Unit/Types/干员.cs:412-417`
- **描述**：敌人与干员重叠时，`pos = Position2 + 零向量.normalized * ...` 得到干员自身位置，没有分离；不重叠时反而 `pos = Vector2.zero` 把敌人传送到地图原点。正常情况（未重叠）恰是应该把敌人推到阻挡距离的分支。
- **解决方案**：
  1. 交换两个分支，或直接 `u.Position = new Vector3(Position.x + direction.x * requiredDistance, ...)`；
  2. 使用与 `AddStop` 相同的位置修正公式，避免重复实现；
  3. 对重叠与未重叠分别给出正确的偏移方向。

### B10. `持续施法.Update` 混用 `LastTarget` 与基类 `LastTargets`，索引越界
- **位置**：`Assets/Scripts/Core/Skill/Types/持续施法.cs:15-17`
- **描述**：循环 `for (int i = LastTarget.Count - 1; ...)` 但条件中访问基类 `protected LastTargets[i]`，两者长度不一致时抛 `IndexOutOfRangeException`，或错误地移除目标。
- **解决方案**：
  1. 将 `LastTargets[i]` 改为 `LastTarget[i]`；
  2. 删除本地 `LastTarget`，统一使用基类 `LastTargets`；
  3. 重命名避免后续混淆。

### B11. `Skill.DoOpen` 访问 `animation[2]` 但只判断长度 > 1
- **位置**：`Assets/Scripts/Core/Skill/Skill.cs:506-518`
- **描述**：`if (animation != null && animation.Length > 1)` 后直接访问 `animation[2]`，当 `OverwriteAnimation` 只有 2 段时抛 `IndexOutOfRangeException`。
- **解决方案**：
  1. 条件改为 `animation.Length >= 3`；
  2. 对 `animation[2]` 做 `ElementAtOrDefault` 或长度校验；
  3. 导表时校验 `OverwriteAnimation` 长度。

### B12. `Skill` 随机轰炸点在候选点用尽后访问 `al[0]` 越界
- **位置**：`Assets/Scripts/Core/Skill/Skill.cs:707-717`
- **描述**：当 `HitCount > AttackPoints.Count` 时，`al.Remove(p)` 清空后，下一轮 `Battle.Random.Next(0, al.Count)` 返回 0，`al[0]` 抛 `ArgumentOutOfRangeException`。
- **解决方案**：
  1. 循环内 `if (al.Count == 0) break`；
  2. 改用 `while (ps.Count < count && al.Count > 0)`；
  3. 配置侧校验 `HitCount` 不超过 `AttackPoints` 数量。

### B13. `Skill` 仅配置 `OrderExpression` 时 `tempEvaluator` 未初始化
- **位置**：`Assets/Scripts/Core/Skill/Skill.cs:129-135, 1361-1363`
- **描述**：`tempExpressionEngine` 只在 `SkillCondition` 非空时创建；只配置 `OrderExpression` 的技能在 `GetSortOrder3` 中调用 `tempExpressionEngine.Evaluate<float>(...)` 会 `NullReferenceException`。
- **解决方案**：
  1. `GetSortOrder3` 中先判空并给默认排序值；
  2. `Init` 中只要 `OrderExpression` 非空也初始化 evaluator；
  3. 将“条件编译”与“排序表达式编译”统一到同一个初始化方法。

### B14. `Database.AddAsync` 从 Addressables 读取后没有回写 `text`
- **位置**：`Assets/Scripts/Database.cs:313-327`
- **描述**：当热更路径无文件时，`Addressables.LoadAssetAsync` 的结果赋给局部变量 `txt` 后未赋给 `text`；随后 `if (string.IsNullOrEmpty(text)) return;` 成立并直接返回。真机/AssetBundle 环境下配置表实际永远加载不进来。
- **解决方案**：
  1. 在读取后执行 `text = operation.Result?.text;` 再判断；
  2. 删除注释掉的 `WaitForCompletion` 残留代码；
  3. 使用 `operation.Result` 判空并 `Addressables.Release` 释放句柄。

### B15. `Dungeon.GainUnit` 新干员分支引用空变量 `c`
- **位置**：`Assets/Scripts/Dungeon/Dungeon.cs:119-140`
- **描述**：`AllCards.Find` 找不到时 `c == null`，`else` 分支 `CardId = c.UnitId` 必然 `NullReferenceException`。`DungeonManager.PrepareDungeon()` 首次 `GainUnit(0)` 时 `AllCards` 为空，肉鸽流程启动即崩。
- **解决方案**：
  1. 将 `c.UnitId` 改为 `cardId`；
  2. 在 else 分支重新取 `CardData` 并校验 `units` 长度；
  3. `GainUnit` 入口校验 `cardId` 有效性。

### B16. `Dungeon.getTileBattleMap` 固定返回 null，`updateSight` 向 HashSet 添加 null
- **位置**：`Assets/Scripts/Dungeon/Dungeon.cs:204-210, 353-356`
- **描述**：`getTileBattleMap()` 实现被注释，直接 `return null`；`updateSight` 中 `tile.MapId = null` 后执行 `usingMap.Add(tile.MapId)` 抛 `ArgumentNullException`，且 `Database.Instance.GetMap("Rouge", null)` 读到无效数据，后续肉鸽战斗无法进行。
- **解决方案**：
  1. 恢复 `getTileBattleMap` 抽取逻辑并保证返回非空地图 Id；
  2. 在 `updateSight` 中对返回值为 null/空时跳过分配或使用默认图；
  3. 未实现前先 `continue` 并打日志，避免崩溃。

### B17. `Dungeon.buildHeal` 对角线取格无边界保护，且 `Seed.Next` 参数可能非法
- **位置**：`Assets/Scripts/Dungeon/Dungeon.cs:251-260, 277-283, 300-306`
- **描述**：`int line = Seed.Next(4, X+Y-4-used.Count)` 后直接 `Tiles[line - i, i]`；当 `line - i` 为负或超过 `X-1` 时，数组访问先抛 `IndexOutOfRangeException`，`t != null` 判断来不及执行；小尺寸地图下 `Seed.Next(min,max)` 的 `max < min` 也会抛异常。当前 `RebuildMap(8,4)` 恰好安全，但接口不具备通用性。
- **解决方案**：
  1. 在数组访问前用 `line - i >= 0 && line - i < Tiles.GetLength(0)` 守卫；
  2. 用 `Mathf.Clamp` 将 line 限制在有效范围，并保证 `Random.Range(min, max)` 参数合法；
  3. 改为先收集有效坐标列表再随机抽取，避免对角线公式。

### B18. `DungeonBuilder.ReBuild` 回收错误对象，旧地块未回收且 `Pool.Despawn(null)` 崩溃
- **位置**：`Assets/Scripts/Dungeon/View/DungeonBuilder.cs:12-28`
- **描述**：`foreach (Transform child in map.transform)` 中调用 `Pool.Despawn(map.GetComponent<DungeonTileController>())`——取的是根节点组件（通常为 null），`Pool.Despawn(null)` 第一行 `obj.gameObject` 抛 `NullReferenceException`；即使不抛，`child` 上的 `DungeonTileController` 也从未被回收，旧 tile 全部泄漏。
- **解决方案**：
  1. 改为 `Pool.Despawn(child.GetComponent<DungeonTileController>())` 并判空；
  2. 删除恒假的 `if (child == map.transform)`；
  3. 重建前先清空父节点或使用对象池 `DespawnAll`。

### B19. `DungeonTileController` 中 `enemyModel/UnitData` 未初始化即使用
- **位置**：`Assets/Scripts/Dungeon/View/DungeonTileController.cs:31-40, 74-85`
- **描述**：`BuildBuildingModel` 中 `enemyModel` 的实例化与 `UnitData` 赋值被注释，函数开头 `enemyModel.transform` 抛 `NullReferenceException`；`ShowDie` 同样从 `enemyModel` 取 `SkeletonAnimation` 会崩溃。`SetDark(false)` 在战斗格有 `MapId` 时会调用 `BuildBuildingModel` 触发问题。
- **解决方案**：
  1. 在 `BuildBuildingModel` 中先 `ResHelper.Instantiate` 创建 `enemyModel` 并给 `UnitData` 赋值；
  2. 入口处对 `enemyModel/UnitData` 判空，未实现时跳过；
  3. 在完整逻辑完成前先注释掉 `SetDark` 中的调用。

### B20. `ShowRange` 多边形分支未判空
- **位置**：`Assets/Scripts/MapBuild/ShowRange.cs:121-142`
- **描述**：多边形分支直接调用 `GetRelativePos`（内部访问 `targetObject.transform`），且对 `LineT/LineL/LineR/LineB/PointTR/PointBR/PointBL/PointTL` 直接 `SetActive(false)`，这些物体未在 Inspector 配置或 `targetObject` 为空时会 `NullReferenceException`。
- **解决方案**：
  1. `InitRangeDisplay` 开头对 `targetObject` 判空并 return；
  2. 对全部显示物体使用 `?.SetActive(false)`；
  3. 统一复用 `HideAllRangeObjects` 的判空逻辑。

### B21. `ShowRange.ApplyOffsetToSingleObject` 使用 `+=` 导致偏移持续漂移
- **位置**：`Assets/Scripts/MapBuild/ShowRange.cs:89-99`
- **描述**：`ApplyUnitOffset` 每次在现有 `localPosition` 上累加 `offset`；`Init/UpdateRange` 多次调用后，范围显示会在一轮又一轮偏移上继续叠加，越漂越远。
- **解决方案**：
  1. 记录初始 `localPosition`，基于基准位置计算（用 `=` 而不是 `+=`）；
  2. 只在首次初始化或 `unitWorldPos/unitGridPos` 变化时应用偏移；
  3. 用父节点整体偏移，子物体保持相对位置。

### B22. `StandPicDownLoadTool` 用 `IndexOf` 负值调用 `Substring`
- **位置**：`Assets/Scripts/Tool/StandPicDownLoadTool.cs:80-86`
- **描述**：`htmlText.IndexOf(...)` 找不到目标时返回 -1，`Substring(startIndex - 6, 6)` 使用负索引抛 `ArgumentOutOfRangeException`；即使找到但 `startIndex < 6` 同样越界。
- **解决方案**：
  1. 先判断 `startIndex >= 6`，否则日志并 `yield break`；
  2. 使用正则或 HTML 解析库提取图片路径；
  3. 将字符串截取逻辑封装并加单元测试。

### B23. `MapManager.Build` 重复调用不清理旧地块
- **位置**：`Assets/Scripts/MapBuild/MapManager.cs:301-321`
- **描述**：`Build(GridInfo[,])` 每次为每个格子 `new GameObject(...).AddComponent<MapGrid>()`，没有清理已有子物体；重复加载/重建地图会叠加大量旧地块、旧碰撞体，`init()` 重建的 `Grids` 数组也只指向新地块，旧对象泄漏在场景中。
- **解决方案**：
  1. `Build` 前销毁/回收已有 `MapGrid` 子物体（编辑器用 `DestroyImmediate` 或对象池）；
  2. 重建后清理 `Grids` 引用；
  3. 用对象池管理地编地块。

### B24. `MapManager.SelectGrid` 的 `TaskCompletionSource` 会被覆盖
- **位置**：`Assets/Scripts/MapBuild/MapManager.cs:65-71`
- **描述**：`SelectGrid` 每次 new 一个 `tcs` 赋给字段；若上一次未点击完成时再次调用，旧等待者永远无法完成；`tcs.SetResult` 也未使用 `TrySetResult` 保护。
- **解决方案**：
  1. 创建新 `tcs` 前对旧的 `TrySetCanceled`，或使用队列；
  2. 若 `choose` 已为 true 则复用当前 `tcs` 或直接报错；
  3. 引入 `CancellationToken` 支持超时/取消。

### B25. `DungeonCamera` Z 轴远端钳制条件写反
- **位置**：`Assets/Scripts/Dungeon/View/DungeonCamera.cs:50-51`
- **描述**：两个 `if` 都在 `z < 阈值` 时向 `+z` 推，第二个本应限制远端边界却写成同向，相机远端完全不受限。
- **解决方案**：
  1. 第二个条件改为 `>` 且 `moveDir.z = -speed`；
  2. 移动后使用 `Mathf.Clamp` 钳制坐标；
  3. 抽取边界常量并注释。

### B26. `SpineImportEditor` 只读 Excel 且 `sb.Clear()` 丢弃收集结果
- **位置**：`Assets/Editor/SpineImportEditor.cs:60-107`
- **描述**：先收集动画信息写入 `sb`，随后 80 行 `sb.Clear()` 丢弃；`FileAccess.Read` 打开 Excel 后只修改内存 `DataTable`（`sheet.Rows[i][62] = ...`）但从未保存回 `battle.xlsx`，最终只把 `sb` 复制到剪贴板，回写 Excel 的意图未实现。
- **解决方案**：
  1. 使用 ExcelDataWriter/EPPlus 打开并保存 xlsx，将修改写回文件；
  2. 若只需要剪贴板输出，删除无用的 `sheet.Rows[i][62]` 赋值与重复构建；
  3. 保存前使用 `FileAccess.ReadWrite` 并显式 flush。

### B27. `DisplayObjectEditor` 未判空 `PackageItem`
- **位置**：`Assets/Editor/FairyGUI/DisplayObjectEditor.cs:44-50`
- **描述**：`UIPackage.GetItemByURL` 在包未加载/资源缺失时返回 null，随后 `pi.name`/`pi.owner.name` 抛 `NullReferenceException`，导致 Inspector 报错。
- **解决方案**：
  1. 访问前判断 `pi != null`，为空显示 Missing；
  2. 使用 `UIPackage.GetItemByURL` 的判空封装；
  3. 资源缺失时提供清除/修复按钮。

### B28. `MapGrid.AutoBuild` 延迟销毁导致缓存到旧 Renderer
- **位置**：`Assets/Scripts/MapBuild/MapGrid.cs:54-76`
- **描述**：`Destroy(transform.GetChild(0).gameObject)` 到帧末才真正销毁，随后 `SetParent` 新物体并 `GetComponentInChildren<Renderer>()` 很可能拿到旧子物体的 Renderer；帧末旧物体销毁后缓存失效，`ChangeHighLight` 等逻辑失效。
- **解决方案**：
  1. 直接缓存新实例化 `go` 的 Renderer（`go.GetComponentInChildren<Renderer>()`）；
  2. 编辑器环境下使用 `DestroyImmediate` 清理旧子物体；
  3. 先实例化新物体再销毁旧物体。

---


## 附录：B 项二次审查与修复记录

> 本次按用户要求对 B1–B28 再次审查并直接更正仍然存在的问题；B15–B19、B25 因 Dungeon 已废弃，按用户要求跳过。已修复且无需再改动的条目仅给出结论；本次实际改动的条目附前后代码对比。

### B1 / B2. `Team/UnitSkill` 边界校验

- **审查结论**：`battleConfig.Team` 的空值判断当时已存在，但 `UnitSkill` 的边界判断仍错误：`i > UnitSkill.Count` 在 `i == Count` 时越界。
- **原问题**：技能列表长度为 `Count` 时，索引 `Count` 会越界。
- **现采用方案**：将 `>` 改为 `>=`。

前后对比：

```csharp
// Battle.cs（约 122 行）
// 原
CreatePlayerUnit(unitInput, i > battleConfig.Team.UnitSkill.Count ? 0 : battleConfig.Team.UnitSkill[i]);
// 现
CreatePlayerUnit(unitInput, i >= battleConfig.Team.UnitSkill.Count ? 0 : battleConfig.Team.UnitSkill[i]);

// BattleManager.cs（约 102 行）
// 原
await ResHelper.Prepare(..., i > battleConfig.Team.UnitSkill.Count ? -1 : battleConfig.Team.UnitSkill[i]);
// 现
await ResHelper.Prepare(..., i >= battleConfig.Team.UnitSkill.Count ? -1 : battleConfig.Team.UnitSkill[i]);
```

### B3. `Unit.Init` 全局技能合并

- **审查结论**：此前“回写共享配置”的代码已被注释，但局部 `skillsList` 合并后没有使用，导致全局技能实际未学习。
- **现采用方案**：遍历局部 `skillsList`，并保护 `LearnSkill` 返回 null 的情况；同时为 `LearnSkill` 增加创建失败时 `return null`，避免后续空引用。

前后对比：

```csharp
// Unit.cs（原）
List<int> skillsList = UnitData.Skills != null ? UnitData.Skills.ToList() : new List<int>();
skillsList.AddRange(Database.Instance.globalSkills);
if (UnitData.Skills != null)
    for (int i = 0; i < UnitData.Skills.Length; i++)
    {
        int skillId = UnitData.Skills[i];
        var skill= LearnSkill(skillId);
        ...
    }

// Unit.cs（现）
List<int> skillsList = UnitData.Skills != null ? UnitData.Skills.ToList() : new List<int>();
skillsList.AddRange(Database.Instance.globalSkills);
for (int i = 0; i < skillsList.Count; i++)
{
    int skillId = skillsList[i];
    var skill = LearnSkill(skillId);
    if (i == 0) FirstSkill = skill;
    if (skill != null && skill.SkillData.Data?.GetStr("ElementType") is not null)
        ElementOutBreak.Add(skill);
}

// LearnSkill 增加 null 保护
if (skill == null)
{
    Debug.Log(skillConfig.Type);
    TipManager.Instance.ShowTip("获取技能类型失败" + skillConfig.Type);
    return null;
}
```

### B4. `Unit.Trigger` 元素爆发条件

- **审查结论**：`||` 恒真的问题当时已改为 `&&`，但 else 分支在事件栈为空或 `Peek().Skill` 为 null 时仍可能空引用。
- **现采用方案**：提取 `eventSkill` 并判空，再比较元素类型。

前后对比：

```csharp
// Unit.cs（原）
else
{
    if (skill.SkillData.Data?.GetStr("ElementType") == Battle.TriggerDatas?.Peek().Skill.SkillData.Data?.GetStr("ElementType") && IfAlive)
        skill.Start();
}

// Unit.cs（现）
else
{
    var eventSkill = Battle.TriggerDatas != null && Battle.TriggerDatas.Count > 0 ? Battle.TriggerDatas.Peek().Skill : null;
    if (eventSkill != null &&
        skill.SkillData.Data?.GetStr("ElementType") == eventSkill.SkillData.Data?.GetStr("ElementType") &&
        IfAlive)
        skill.Start();
}
```

### B5. `Unit.GainChild` 重复初始化

- **审查结论**：重复 `unit.Init()` 当时已注释；但 `CreatePlayerUnit(int id)` 未设置 `MainSkillId`，`GainChild` 的 `mianSkillId` 设置发生在 Init 之后，主技能不生效。
- **现采用方案**：`CreatePlayerUnit(int id, int skill = 0)` 增加技能参数并在 Init 前设置；`GainChild` 传参调用。

前后对比：

```csharp
// Battle.cs（原）
public Units.干员 CreatePlayerUnit(int id)
{
    ...
    unit.Id = id;
    unit.Battle = this;
    unit.Init();
    ...
}

// Battle.cs（现）
public Units.干员 CreatePlayerUnit(int id, int skill = 0)
{
    ...
    unit.Id = id;
    unit.MainSkillId = skill;
    unit.Battle = this;
    unit.Init();
    ...
}

// Unit.cs（原）
var unit = Battle.CreatePlayerUnit(id);
Children.Add(unit);
unit.MainSkillId = mianSkillId;
//unit.Init();

// Unit.cs（现）
var unit = Battle.CreatePlayerUnit(id, mianSkillId);
Children.Add(unit);
// CreatePlayerUnit 内部已 Init，不要再重复 Init；主技能已在 Init 前传入
```

### B6. `Buff抵挡.Init` 遍历修改集合

- **审查结论**：遍历方式当时已改为倒序 `for`；本次补充 `buff.Unit == null` 保护。

前后对比：

```csharp
// Buff抵挡.cs（原）
Buff buff = Unit.Buffs[i - 1];
if (buff.Unit.Buffs.Any(x => x is Buff可抵挡))

// Buff抵挡.cs（现）
Buff buff = Unit.Buffs[i - 1];
if (buff.Unit == null) continue;
if (buff.Unit.Buffs.Any(x => x is Buff可抵挡))
```

### B7. `Bullet.AddBuff` 未设置 `Bullet`

- **审查结论**：审查确认已修复（`newBuff.Bullet = this;`），未再改动。

### B8. `DynamicTargetSelector.FilterTargets` 筛选结果未生效

- **审查结论**：问题仍然存在。
- **现采用方案**：筛选器改为在前一个结果上叠加；并增加 `configList` 空值保护。

前后对比：

```csharp
// DynamicTargetSelector.cs（原）
IEnumerable<Unit> filteredUnits = targets;
for (int i = 0; i < configList.Count; i++)
{
    ...
    filteredUnits = targets.Where(keySelector);
}
var result = filteredUnits.ToList();

// DynamicTargetSelector.cs（现）
if (configList == null || configList.Count == 0) return targets;
IEnumerable<Unit> filteredUnits = targets;
for (int i = 0; i < configList.Count; i++)
{
    ...
    filteredUnits = filteredUnits.Where(keySelector);
}
var result = filteredUnits.ToList();
```

### B9. `干员.CheckBlock` 阻挡位置

- **审查结论**：审查确认已修复（重叠判断改为 `sqrMagnitude`，未重叠时按阻挡距离推出），未再改动。

### B10. `持续施法` 混用 `LastTarget/LastTargets`

- **审查结论**：审查确认已修复（`LastTargets[i]` 已改为 `LastTarget[i]`），未再改动。

### B11. `Skill.DoOpen` 动画数组越界

- **审查结论**：审查确认已修复（`animation[2]` 访问前增加 `animation.Length > 2` 判断），未再改动。

### B12. `Skill` 随机轰炸候选点越界

- **审查结论**：审查确认已修复（`al.Count == 0` 时 `break`），未再改动。

### B13. `Skill` 排序表达式引擎未初始化

- **审查结论**：问题仍部分存在：条件改为“两个表达式同时非空”才创建引擎，仅配置 `OrderExpression` 时仍会空引用。
- **现采用方案**：任一表达式非空即创建引擎；`SkillCondition` 非空时才执行 `FilterTargets` 预编译。

前后对比：

```csharp
// Skill.cs（原）
if (!string.IsNullOrEmpty(SkillData.SkillCondition) && !string.IsNullOrEmpty(SkillData.OrderExpression))
{
    tempExpressionEngine = new UnifiedExpressionEngine(Unit, new List<Unit>());
    tempExpressionEngine.FilterTargets(SkillData.SkillCondition);
}

// Skill.cs（现）
if (!string.IsNullOrEmpty(SkillData.SkillCondition) || !string.IsNullOrEmpty(SkillData.OrderExpression))
{
    tempExpressionEngine = new UnifiedExpressionEngine(Unit, new List<Unit>());
    if (!string.IsNullOrEmpty(SkillData.SkillCondition))
        tempExpressionEngine.FilterTargets(SkillData.SkillCondition);
}
```

### B14. `Database.AddAsync` 未回写 `text`

- **审查结论**：审查确认已修复（`text = operation.Result?.text;`），未再改动。

### B15–B19、B25（Dungeon 相关）

- **审查结论**：用户已确认 Dungeon 废弃，本次按用户要求跳过，不做修改。

### B20. `ShowRange` 多边形分支未判空

- **审查结论**：`targetTile` 空值保护当时已存在，但显示物体仍直接 `SetActive(false)`。
- **现采用方案**：全部改为 `?.SetActive(false)`。

前后对比：

```csharp
// ShowRange.cs（原）
if (polygonRange.Contains(GetRelativePos(0, 1))) LineT.SetActive(false);
...
if (polygonRange.Contains(GetRelativePos(1, 0))) LineR.SetActive(false);

// ShowRange.cs（现）
if (polygonRange.Contains(GetRelativePos(0, 1))) LineT?.SetActive(false);
...
if (polygonRange.Contains(GetRelativePos(1, 0))) LineR?.SetActive(false);
```

### B21. `ShowRange` 偏移漂移

- **审查结论**：审查确认已修复（偏移改为基于 `targetTile.transform.localPosition` 计算，不再 `+=`），未再改动。

### B22. `StandPicDownLoadTool` 负索引 `Substring`

- **审查结论**：问题仍然存在。
- **现采用方案**：`startIndex < 6` 时提示并 `yield break`，避免负索引。

前后对比：

```csharp
// StandPicDownLoadTool.cs（原）
int startIndex = htmlText.IndexOf(...);
var next = htmlText.Substring(startIndex - 6, 6);

// StandPicDownLoadTool.cs（现）
int startIndex = htmlText.IndexOf(...);
if (startIndex < 6)
{
    Debug.LogWarning($"未在页面中找到立绘_{name}_1，跳过下载");
    yield break;
}
var next = htmlText.Substring(startIndex - 6, 6);
```

### B23. `MapManager.Build` 重复创建

- **审查结论**：当时已加入清理循环，但 `mapGrids` 从未初始化，首次调用会 `NullReferenceException`。
- **现采用方案**：`mapGrids` 为 null 时遍历子物体兜底清理；随后初始化数组并逐个登记。

前后对比：

```csharp
// MapManager.cs（原）
for (int i = mapGrids.Length; i > 0; i--)
{
    DestroyImmediate(mapGrids[i - 1].gameObject);
}
for (int i = 0; i < infos.GetLength(0); i++) ...

// MapManager.cs（现）
if (mapGrids != null)
{
    for (int i = mapGrids.Length - 1; i >= 0; i--)
        if (mapGrids[i] != null) DestroyImmediate(mapGrids[i].gameObject);
}
else
{
    for (int i = transform.childCount - 1; i >= 0; i--)
    {
        var child = transform.GetChild(i);
        if (child.GetComponent<MapGrid>() != null) DestroyImmediate(child.gameObject);
    }
}
mapGrids = new MapGrid[infos.GetLength(0) * infos.GetLength(1)];
for (int i = 0; i < infos.GetLength(0); i++) ...
```

### B24. `MapManager.SelectGrid` 旧任务挂起

- **审查结论**：问题仍然存在。
- **现采用方案**：创建新 `TaskCompletionSource` 前，取消未完成的旧任务。

前后对比：

```csharp
// MapManager.cs（原）
public async Task<MapGrid> SelectGrid()
{
    choose = true;
    tcs = new TaskCompletionSource<MapGrid>();
    var result = await tcs.Task;
    choose = false;
    return result;
}

// MapManager.cs（现）
public async Task<MapGrid> SelectGrid()
{
    if (tcs != null && !tcs.Task.IsCompleted)
    {
        tcs.TrySetCanceled();
        choose = false;
    }
    choose = true;
    tcs = new TaskCompletionSource<MapGrid>();
    var result = await tcs.Task;
    choose = false;
    return result;
}
```

### B26. `SpineImportEditor` 未写回 Excel

- **审查结论**：问题仍然存在（`sb.Clear()` 丢弃收集结果；只读打开 Excel，修改内存 DataTable 后未保存）。
- **现采用方案**：删除 `sb.Clear()`；读取阶段只记录回写项，读取完成后用 EPPlus 打开并保存 `Excel/battle.xlsx` 的第 63 列；`SpineMoveAnimation` 与 `SpinePrefab` 去掉无用的 `async void`。

前后对比（关键部分）：

```csharp
// SpineImportEditor.cs（原）
sb.Clear();
using (FileStream file = new FileStream("Excel/battle.xlsx", FileMode.Open, FileAccess.Read, ...))
{
    ...
    sheet.Rows[i][62] = dic[(string)sheet.Rows[i][0]];   // 只改内存，从未保存
}
UnityEngine.GUIUtility.systemCopyBuffer = sb.ToString();

// SpineImportEditor.cs（现）
var writeBack = new Dictionary<int, string>();
var markMissing = new HashSet<int>();
using (FileStream file = new FileStream("Excel/battle.xlsx", FileMode.Open, FileAccess.Read, ...))
{
    ...
    if (dic.TryGetValue(id, out var animation)) { sb.Append(animation + "\r\n"); writeBack[i] = animation; }
    ...
}
using (ExcelPackage package = new ExcelPackage(new FileInfo("Excel/battle.xlsx")))
{
    var worksheet = package.Workbook.Worksheets["UnitData"];
    foreach (var kv in writeBack) worksheet.Cells[kv.Key + 1, 63].Value = kv.Value;
    ...
    package.Save();
}
AssetDatabase.Refresh();
UnityEngine.GUIUtility.systemCopyBuffer = sb.ToString();
```

### B27. `DisplayObjectEditor` 未判空

- **审查结论**：审查确认已修复（`if (pi != null)`），未再改动。

### B28. `MapGrid.AutoBuild` 旧 Renderer 缓存

- **审查结论**：问题仍然存在；同时 `Renderer.material.color == null` 恒为 false 且每次访问 `.material` 都会克隆材质。
- **现采用方案**：直接缓存新实例化 `go` 的 Renderer 与材质实例；`ChangeHighLight` 复用缓存的 `_material`；编辑器下旧子物体用 `DestroyImmediate` 清理。

前后对比：

```csharp
// MapGrid.cs（原）
if (transform.childCount > 0) Destroy(transform.GetChild(0).gameObject);
...
Renderer = GetComponentInChildren<Renderer>();

// MapGrid.cs（现）
if (transform.childCount > 0)
{
    var oldChild = transform.GetChild(0).gameObject;
    if (Application.isPlaying) Destroy(oldChild);
    else DestroyImmediate(oldChild);
}
...
Renderer = go.GetComponentInChildren<Renderer>();
_material = Renderer != null ? Renderer.material : null;
if (_material != null) _color = _material.color;

// ChangeHighLight（原）
Renderer.material.color = bo ? new Color(0.458f, 1, 0.42f) : _color;

// ChangeHighLight（现）
_material.color = bo ? new Color(0.458f, 1, 0.42f) : _color;
```


## 三、v1.3.19 ~ v1.7.8 修复记录（Git 提交摘录）

以下按版本摘录本仓库近期提交中的修复/调整，作为 B 系列清单之后的后续修复日志。具体代码以当前实现为准。

| 版本 | 修复/调整 |
|---|---|
| v1.3.19 | 更新导表逻辑；修复敌人移动时路径点等待/传送延后一个路径点执行的问题 |
| v1.3.20 | 优化编辑器加载体验 |
| v1.3.21 | 增强导表鲁棒性；修复主界面导表设置多次点击后的显示错误 |
| v1.3.22 | 修复导表系统已知 Bug |
| v1.4.0 | 完善安卓兼容 |
| v1.4.1 | 提高导表功能对安卓版本的兼容性 |
| v1.4.2 | 修复 Windows 平台导表错误忽略某些 Excel 路径的 Bug |
| v1.5.0 | 上线新 Skill 框架（JsonSkill）；修改部署干员类技能实现 |
| v1.5.1 | 重构伤害处理逻辑，修改叠加类减伤及弱点伤害实现；修复 JsonSkill 已知问题 |
| v1.5.2 | 修复 Battle 表部分单位数据异常；修复地块属性修改导致敌人重寻路异常 |
| v1.5.3 | 通用地板缩放 |
| v1.5.4 | 血条/技力条显示优化；数值变化类 Buff 与可叠层 Buff 进度条表现优化 |
| v1.5.6 | 新增模型局部偏移（`ModelOffset`）配置 |
| v1.5.7 | `UnitData` 新增起始动画/死亡动画配置；技能动画轮换播放 |
| v1.5.8 | 修复进度条显示已知 Bug |
| v1.5.9 | 扩展召唤技能功能及施法者类型 |
| v1.5.10 | 修复伤害分摊在部分情况下效果不符合预期 |
| v1.5.11 | 修复极端情况下占位符单位 0 被错误加载进战斗 |
| v1.5.12 | 修复无存档数据时编队没有正确初始化 |
| v1.5.13 | 修复“自身血量低于某值”技能条件无法触发；增强技能动画处理鲁棒性 |
| v1.5.14 | 重做召唤实现；修复新版召唤范围参数不生效；移动平台 Debug 调整 |
| v1.5.15 | 修复部分子弹 `lifetime` 未生效；调整技能连发设置 |
| v1.5.16 | `Unit.Init(bool isTmp)` 适配临时单位；修复召唤位移模式移速、临时单位额外索敌弹道/索敌范围异常；可自主索敌弹道支持显示攻击范围 |
| v1.6.0 | 修复特效系统已知 Bug（一次性特效自动回收、对象池状态重置、BoneFollower 重复添加、空引用保护） |
| v1.6.1 | 隐身新增无视阻挡参数；调整反隐/隐身/部署保护判定；敌人新增学习默认主技能；增强召唤相关技能健壮性 |
| v1.6.2 | 修复外部加载本地纹理资源时处理异常的问题 |
| v1.6.3 | 文件结构调整：`UI/Healper` → `Helper`；清理 Excel 临时文件 |
| v1.6.4 | 增加加载战斗的进度显示 |
| v1.6.5 | 重构游戏数据加载：热更 `Data/<表名>/<Excel>.txt` + `_index.txt` 优先，旧单文件/Addressables 回退；Excel 并行导出与排除列表机制 |
| v1.6.6 | NormalModel 增加 DIY 选项；修改重设高度实现；修复平滑时间与实际不符；修复未设置自定义颜色时装置材质透明度失效 |
| v1.6.7 | Spine 资源与项目设置更新 |
| v1.6.8 | Catalog 合并工具更新 |
| v1.6.9 | 修复自定义表达式解析；修复部分页面自定义头像加载；地图创建场景功能调整；弹道追踪/链式弹道追踪；旧版 Buff/Skill 归档与新 Buff/Skill；覆盖动作重构 |
| v1.6.10 | 修复链式弹道无初始目标；参数读取调整；更仿真的子弹追踪 |
| v1.6.11 | 修改默认发射点/受击点；棘刺2/链式弹道兼容非指向技能；弩箭扇形模式；随机直线路径弹道 |
| v1.6.12 | 暴击伤害显示改对象池；UI 更新；修复弩箭/棘刺2已知问题；修正 Spine 导入设置 |
| v1.6.13 | 修改初始化流程；移除测试文件；修复 catalog 合并工具；Android 资源更新 |
| v1.6.14 | 音效系统更新 |
| v1.6.15 | 修复召唤相关 Bug |
| v1.7.0 | 地块皮肤笔刷系统大版本；高台地形参与 Spine 深度遮挡；Unity 升级 2021.3.39f1 |
| v1.7.1 | ArkFx P0~P3；特效来源切换存档持久化；Android 皮肤笔刷/构建依赖；Addressables 细分组 |
| v1.7.2 | 增加 BGM 资源 |
| v1.7.3 | 配置校验强化；独立 ExcelConfigChecker；字符串 Id/ConfigRef/严格 JSON 校验接入 |
| v1.7.6 | 新增火球弹道；弩箭配置升级；`IAfterDamageEffect`；附加损伤修饰器 |
| v1.7.7 | ArkFx UV/池化/参数管线进一步还原 |
| v1.7.8 | 地图 BGM 选择；Database/ConfigTypeRegistry/StrictJsonValidator 等配置校验强化；文档整理 |

另：早期 B 系列中 **B1/B2（Team 空引用）、B3（UnitData.Skills 污染）、B4（元素爆发条件恒真）、B7（Bullet.AddBuff 未设置宿主）、B8（DynamicTargetSelector 筛选结果丢弃）** 已在当前代码中确认修复；P10 与 P12 状态见 `09-代码问题清单.md`。

> v1.7.x 的 ArkFx/配置校验相关修复详细时序与排障已合并进 [24-ArkFx系统现状与能力边界](24-ArkFx系统现状与能力边界.md) 与 [28-Excel配置字符串Id迁移与导表校验](28-Excel配置字符串Id迁移与导表校验.md)，本文只保留版本索引。

