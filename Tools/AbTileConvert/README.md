# AbTileConvert · 官方关卡场景 AB → 地块皮肤

把官方关卡场景 `*.ab` 里的地形积木切成**单格地块**，配上对应材质/贴图，产出模拟器可用的地块皮肤数据。
设计目标：**换关卡只换参数，不换代码**。

相关文档：[34-原版AB模型与材质提取方案](../../Docs/开发者文档/34-原版AB模型与材质提取方案.md)、
[33-地块皮肤制作与分发流程](../../Docs/开发者文档/33-地块皮肤制作与分发流程.md)、
[诊断：场景自带材质导致章节批量导出失败](DIAGNOSIS-场景自带材质导出失败.md)（材质解析 / 主题判定 / 同名异材质三层问题的排查记录）。

## P3.0 双平台

默认 `--platform both`。批量界面可选单端和“仅复用已有转换缓存”。已切块的目录可直接交给 `bake.py`，支持一次传入多个目录。双端安装加 `--install-streaming`。命令示例和构建中断恢复见[双平台发布流程](../../Docs/开发者文档/35-外部皮肤包全流程.md)。

## 用法

```powershell
# 单个关卡：出报告 + 模型 + 材质贴图
python -B -X utf8 Tools/AbTileConvert/convert.py ^
  --scene "<AB>/scenes/obt/roguelike/ro6/level_rogue6_5-1/level_rogue6_5-1.ab" ^
  --out   Library/SkinAudit/abtile/rogue6_5-1

# 只看候选家族（人工确认 token 用，不导出）
python -B -X utf8 Tools/AbTileConvert/convert.py --scene <ab> --out <dir> --report-only

# 让「顶面平面补捞」的家族也参与导出
... --auto-extend

# 自定义家族 token（默认 tiles|playground）
... --family-regex "tiles|playground|nopass"

# 尺寸/材质分布探针（调阈值用）
python -B -X utf8 Tools/AbTileConvert/probe.py <scene.ab>

# 预览：把切块渲染成 PNG（单独的模型图 + 合并的联络表）
python -B -X utf8 Tools/AbTileConvert/preview.py Library/SkinAudit/abtile/level_rogue6_5-1
python -B -X utf8 Tools/AbTileConvert/preview.py Library/SkinAudit/abtile/*        # 多关卡各出一张

# 或者导出时顺带出预览
python -B -X utf8 Tools/AbTileConvert/convert.py --scene <ab> --out <dir> --preview

# 打成 Unity 皮肤包（Unity 2021.3.39f1 批处理，约 15~25 秒）
python -B -X utf8 Tools/AbTileConvert/emit_bake.py Library/SkinAudit/abtile/level_rogue6_5-1
python -B -X utf8 Tools/AbTileConvert/bake.py Library/SkinAudit/abtile/level_rogue6_5-1
```

编辑器里也可以直接用菜单：**Tools → 地图换皮 → 从 AbTileConvert 目录导出自定义皮肤包**
（`Assets/Scripts/MapBuild/Editor/AbTileBaker.cs`，选目录后自动烘焙并导出到 `Release/CustomTiles/<平台>/`）。

`<AB>` = `<Arknights>/Arknights_Data/StreamingAssets/AB/Windows`，可用 `--ab-root` 覆盖。

## 产物

| 文件 | 内容 |
|---|---|
| `report.json` | 场景摘要、块数、kind 分布、命中/补捞家族、实例→模型映射 |
| `candidates.json` | 全部家族评分（块数 / 单格数 / 网格对齐数 / 共有顶面 / 顶面分布） |
| `models/<id>.json` | 去重后的地块模型（kind、归一化顶点、UV、材质槽） |
| `art.json` | 用到的材质（shader、关键字、浮点/颜色、贴图槽与 scale/offset） |
| `textures/*.png` | 贴图（**法线是 BC5 两通道，导出时重建 Z**） |
| `preview/sheet.png` | 联络表：每格一个切块，标注 kind / id / 三角形数（`--preview` 或 `preview.py` 生成） |
| `preview/<kind>_<id>.png` | 单个切块 256×256 渲染图 |

## 规则（都有实测依据）

1. **坐标**：官方场景是 **Z-up**（XY 平面 + Z 高度），转换 `(x, y, z) → (x, -z, y)`，与 JT8-3 脚本一致。
2. **切块**：地形全部静态合批，用 `MeshRenderer.m_StaticBatchInfo`(firstSubMesh/subMeshCount) 切一个块；
   非合批的走自身 Transform 世界矩阵。顶点布局按 `m_VertexData.m_Channels` 自适应（实测 stride 56/60 两套）。
3. **家族**：块按名字去掉序号分组，默认 token `tiles|playground` 命中瓦片家族。
   实测 5 个关卡全部命中；`S_export_cube` 这类名字相似但顶面不共面的家族不会被误选。
4. **kind 靠几何**：`0.60 ≤ XZ ≤ 1.32` 为单格；`Y > 0.30` 判 high，否则 ground。
   同一家族里 ground/high 是混在一起的（`S_playground_tiles01_final` 里两者都有）。
5. **顶面补捞**：未被 token 命中，且「单格块顶面落在已知甲板平面（±0.03）」+「网格对齐 ≥80%」
   + 「底面也在已知基面内 **或** 是零厚度贴片」的家族，作为 `suggested_families` 报告。
   默认**不参与导出**，加 `--auto-extend` 才会带上；必须人工过一眼：
   `level_main_04-04` → `S_common_nopass`（真瓦片，2 块）；`level_main_10-05` → `S_patch`（疑似贴花，13 块）；JT8-3 无补捞。
6. **归一化**：中心对齐 → 顶面 y=0 → XZ 归一到 1 格；high 额外把高度压到 0.4。
   法线按逆缩放变换（`n /= scale`）。
7. **模型指纹**：`kind + sha256(量化 1e4 的 位置/法线/UV + 材质槽)` 前 12 位，同主题内跨关卡按指纹去重。实际存档 ID 见下方的持久化索引。

## 已验证（2026-12-17，Windows，Unity 2021.3.39f1）

| 关卡 | 块数 | 命中家族 | 瓦片块 | 模型（ground/high） | 材质 |
|---|---|---:|---:|---|---|
| level_main_08-17 | 194 | `S_playground_tiles01_final` 等 3 个 | 81 | 20（13 / 7） | MT_Bridge、MT_Bridge_Common |
| level_rogue6_5-1（花海） | 188 | `S_playground_Low` / `_high` | 85 | 33（17 / 16） | MT_FlowerSea |
| level_rogue6_1-1（树海） | — | 同上 | 50 | 23（17 / 6） | MT_TreeSea |
| level_main_04-04 | — | `S_playground` / `_broken` + `S_common_nopass` | 94 | 37（20 / 17） | MT_Chernobog_* |
| level_main_10-05 | — | `S_playground_type` / `_high` | 37 | 15（11 / 4） | MT_VTA |
| level_main_00-01 | — | `S_Ground_tiles_Qcity` | 14 | 3（3 / 0） | MT_Qcity |

**JT8-3 交叉验证**：通用工具跑出 81 块 → 20 模型（13 ground + 7 high），与专用脚本
`Tools/JT83/extract.py` 以及文档记录的「13 款地面 + 7 款高台」**完全一致**。

## 模块

| 文件 | 职责 |
|---|---|
| `abio.py` | UnityPy + LZ4AK 补丁、AB 加载、CAB→文件索引（复用 `Tools/arkfx_merge.py`） |
| `scene.py` | 场景解析：GameObject/Transform/MeshRenderer/Mesh，通道自适应顶点解码，静态合批切片 |
| `tiles.py` | 切块、分类、归一化、计算几何指纹 |
| `skin_registry.py` | 保存指纹、永久模型 ID 与固定分片的映射 |
| `theme_export.py` | 按章节和主题合并、去重、导出分片 |
| `families.py` | 家族分组、评分、顶面补捞 |
| `materials.py` | 材质/贴图读取，BC5 法线 Z 重建，PNG 导出 |
| `convert.py` | CLI：场景 → 报告 + 模型 + 材质 |
| `stage_names.py` | 从 ArknightsGameData 生成「场景 → 章节/活动」对照表 `stage_names.json` |
| `trap_index.py` | 扫 `arts/maps/**/trap/**` 生成地图装置索引 `trap_index.json`（255 条：trap 名 / AB / 地址 / 材质 / 贴图） |
| `convert_trap.py` | 地图装置 **3D 模型**提取（与地块同格式输出，`--trap <名>|all`） |
| `reorg_dungeon_tile.py` | 整理 `Assets/Bundles/CustomizationModel` 目录（已执行，幂等） |
| `naming.py` | 命名：`packId` / `id` / `name` / `displayName`（章节/活动前缀 + 内置风格） |
| `apply_catalog_names.py` | 把新前缀写回内置 `TileSkinCatalog.json` 与盘点表（`--apply` 才写） |
| `probe.py` | 尺寸/材质分布探针，用于校准阈值 |
| `preview.py` | 软件光栅化预览（z-buffer + 贴图采样 + Lambert），出 `preview/sheet.png` |
| `emit_bake.py` | 把目录压成 Unity 侧 `bake.json`（扁平数组，`JsonUtility` 直读，无 Newtonsoft 依赖） |
| `bake.py` | 搭隔离工程 → 跑 Unity 批处理 → 校验 zip（清单 / SHA / 包内键 / Mesh·Material·Texture2D）；`pack.json` 会带上 `displayNames`（笔刷中文显示名） |
| `Assets/Scripts/MapBuild/Editor/AbTileBaker.cs` | Unity 编辑器脚本：bake.json → 贴图/材质/Mesh/Prefab → `CustomTilePack.Export` |

## 已知限制 / 后续

- 已支持 Windows 和 Android 独立包。默认按章节导出，逐关调试包与主题包分别编号。
- 单格范围 0.60～1.32，厚度阈值默认自动估计，无法区分时回退到 0.30。
- 材质只做 Standard/Unlit 属性映射，`StandardBloomAndWaving`、`Dissolve`、`Water` 等行为不还原。
- 命中家族里的装饰（decor）会导出，多格模型（multi）会跳过。

## 产物位置

默认写到 `Library/SkinAudit/abtile/<关卡名>/`（`Library/` 已被 git 忽略，属本地产物，可随时重跑）。
每个目录：`report.json`、`candidates.json`、`models/*.json`、`art.json`、`textures/*.png`、`preview/sheet.png`。

## 打成 Unity 皮肤包

`bake.py` 会：

1. 在 `Library/SkinAudit/TileBatch-*/` 为每个平台搭一个最小 Unity 工程（只含 `CustomTilePack.cs` + `AbTileBaker.cs`）；
2. 批处理 `AbTileBaker.BuildBatch`：贴图按槽位设导入参数（法线 → NormalMap，金属度/遮蔽 → 线性）→ Standard 材质
   （`_Mode/_Cutoff/_Glossiness/_Metallic/_BumpScale`、`_ALPHATEST_ON/_EMISSION/_METALLICGLOSSMAP/_NORMALMAP`、
   混合模式与 renderQueue）→ Mesh（多子网格，重算切线）→ Prefab → `CustomTilePack.Export`；
3. 校验产出 zip：`pack.json` 字段、bundle SHA-256、包内模型键 == 清单、Mesh/Material/Texture2D 数量。

产物：`Release/CustomTiles/<平台>/<活动名/章节名>-<主题名>[-NNN]-<win|android>.zip`
（如 `愚人号-goldboat-001-win.zip`、`风雪过境-kjerag-android.zip`；在 zhou-master 里用菜单导出时同样落在 `Release/CustomTiles/<平台>/`）。

已验证（2026-12-17）：

| 关卡 | packId | 模型 | 材质 | 贴图 | bundle | zip | 校验 |
|---|---|---:|---:|---:|---:|---:|---|
| level_rogue6_5-1 | `flowersea_r6_5_1` | 33 | 1 | 4 | 7.0 MB | 6.7 MB | 9/9 OK |
| level_main_08-17 | `bridge_main_08_17` | 20 | 2 | 8 | 2.7 MB | 2.5 MB | 9/9 OK |

包内材质与官方一致：`MT_Bridge_Common` → `_Mode=1 _Cutoff=0.606 _Glossiness=0.049` + `_ALPHATEST_ON`，queue 2450；
`MT_Bridge` → `_Mode=0 _Glossiness=0.5`。安装后由 `CustomTileSkins` 以 `custom/<packId>/<modelId>` 引用。

## 在 Unity 编辑器里导出（实机验证用）

前置：用 Unity 2021.3.39f1 打开 zhou-master，**Build Settings 切到 Windows x64**
（`CustomTilePack.Export` 读的是 `EditorUserBuildSettings.activeBuildTarget`）。

**第 1 步（Python，一条命令）**：场景 AB → 切块 + 材质 + 贴图 + 预览 + `bake.json`

```powershell
python -B -X utf8 Tools/AbTileConvert/convert.py ^
  --scene "<AB>/scenes/obt/roguelike/ro6/level_rogue6_5-1/level_rogue6_5-1.ab" ^
  --out Library/SkinAudit/abtile/level_rogue6_5-1 --preview
```

**第 2 步（Unity 菜单）**：`Tools → 地图换皮 → 从 AbTileConvert 目录导出自定义皮肤包`
→ 选上一步的 `Library/SkinAudit/abtile/level_rogue6_5-1` 目录。

- Unity 菜单与批处理均读取 bake.json 的 packId。移动目录不会改名。
- 过程：在 `Assets/AbTilePacks/<packId>/` 下生成 `Textures/`、`Materials/`、`Meshes/`，包目录第一层是 `<模型ID>.prefab`；
- 结果：`Release/CustomTiles/StandaloneWindows64/<活动名>-<主题名>[-NNN]-win.zip`，导完自动打开所在文件夹；
- `Assets/AbTilePacks/<packId>/` 只是中间产物，可随时删；重跑会先删后建。

**第 2.5 步（Play 模式验证，可选，最快）**

编辑器里 `Application.streamingAssetsPath` 就是 `Assets/StreamingAssets`，所以直接把包放这里就能在 Play 模式看到：

- 导出完成时弹窗选「安装到 StreamingAssets」；或菜单 `Tools → 地图换皮 → 安装皮肤包 ZIP 到 StreamingAssets（Play 模式验证）` 选一个 zip；
- 落地位置：`Assets/StreamingAssets/CustomizationModel/<packId>/`（`pack.json` + `tiles_<packId>.bundle`，该目录已被 gitignore）；
- 直接按 Play → 造图界面 → 皮肤笔刷 → **自定义** → 列表出现 `<packId> · ground_xxxxxxxxxxxx`；
- 启动与手动重扫只从 `StreamingAssets/CustomizationModel` 读取包。旧 LocalLow 目录不再参与。批量工具的 `--install-streaming` 会将校验通过的包安装到当前仓库的主工程，覆盖前备份同名包。
- Windows 构建读取 `<游戏名>_Data/StreamingAssets/CustomizationModel/`（平铺）。Android 请在构建前装对应平台的包：
  `--install-streaming` 会把 Android 包落到 `CustomizationModel/Android/<packId>/`，只从 APK 清单（`filelist.txt`）读取，
  运行时缓存不作为额外安装目录。
- 构建时自动隔离资源并刷新清单。手动预览可运行 `python Tools/make_filelist.py`：**它只把 `CustomizationModel/Android/` 写进清单**（Windows 平铺包被排除，
  否则首启会白拷一份用不上的包）；`Assets/StreamingAssets/` 整目录被 gitignore，装包与清单都不入库。
- 发布时同一 `packId` + 平台的旧版本 zip 会被替换（bundle 不是字节确定性的，每次 sha 都不同，不清理会在 `Release/CustomTiles/<平台>/` 越堆越多）；
  `--platform both` 会逐平台校验 bundle 的 `target_platform`，并强制两端 `(version, unity, packId, ids, displayNames)` 完全一致
  （不一致报「双端存档键不一致」）—— 保证同一张地图在 Windows / Android 认的是同一批 `custom/<packId>/<modelId>`。

**第 3 步（安装 + 进游戏）**

1. 解压 ZIP 到 `<游戏名>_Data/StreamingAssets/CustomizationModel/`，
   得到 `CustomizationModel/<packId>/pack.json` 和 `CustomizationModel/<packId>/tiles_<packId>.bundle`（**不要多套一层目录**）；
2. 重启游戏 → 造图界面 → 皮肤笔刷（`T` 或按钮）→ 点 **自定义**；
3. 列表里出现 `<packId> · ground_xxxxxxxxxxxx` / `high_xxxxxxxxxxxx`，选一个刷到格子上，保存地图，进战斗看效果。

**排障**

| 现象 | 先看什么 |
|---|---|
| 自定义列表里没有新包 | Console 的 `[CustomTile]` 警告；目录层级；`pack.json` 的 `platform` 是否 `StandaloneWindows64`、`unity` 是否 `2021.3.39f1` |
| 有条目但刷上去是空的/报错 | `[CustomTile] 加载失败 ...`；bundle 是否被改动（SHA-256 校验）；bundle 是否在同目录 |
| 导出报“包 ID 不合法” | 核对 bake.json 的 packId 与命令行参数 |
| 导出报“仅支持 Windows x64 或 Android” | Build Settings 没切到 Windows x64 |
| 材质没贴图 / 一片灰 | 看 `bake.json` 里 `mainTex/bumpTex/metalTex/emissionTex` 是否为空、`textures/` 是否缺文件 |

**产物命名**：`Release/CustomTiles/<平台>/<活动名/章节名>-<主题名>[-NNN]-<win|android>.zip`（`Release/` 已 gitignore，随时可重烘）。
- 活动名/章节名取 `naming.group.short`（如 `愚人号`、`风雪过境`、`黑暗时代·上`），主题名直接用**英文主题键**（`goldboat`、`kjerag`、`chernobog_a`，不维护中文映射表）；
- `-NNN` 只在**超过 128 款被拆包**时出现（`-001`/`-002`…，单包不带序号）；
- 末尾固定带平台标识 `-win` / `-android`（两端 zip 混放在同一目录时不会撞名）；
- 缺活动名或主题名的包（装置包等）退回 `<packId>-<平台>`，如 `devices_common_trap_156_dsshell-android.zip`；
- **zip 名不参与任何身份判定**：`packId`、包内目录、`tiles_<packId>.bundle`、`pack.json` 都不变，存档键 `custom/<packId>/<modelId>` 不变；
  发布时按 zip 内 `pack.json` 的 `packId` 清掉同包旧 zip（名字已不含 packId，只能按内容认）。
## 持久化皮肤 ID（2026-12-18）

**[registry/](registry/) 是需要随源码提交和备份的发行数据。** 每个场景、每个活动下的场景风格各有独立的 JSON。索引只含身份信息，不含模型和贴图。清理 Library 不会丢失编号。换工作区或多人构建前先同步索引，同一主题不要在不同副本上独立分配新编号。

| 模式 | 包名示例 | 用途 |
|---|---|---|
| 工作台默认按章节 / 活动聚合 | `theme_act14side_kjerag_a` | 正式分发，按活动 ID 和场景主题在所有关卡间去重 |
| 工作台展开到关卡或直接用 convert.py | `scene_level_act14side_01` | 逐关调试，独立于其他关卡和正式包 |
| 地图装置 | `devices_common_trap_156_dsshell` | 沿用装置专用编号 |

1. 先按位置、法线、UV、索引和材质槽计算指纹。材质名称不变时单独更新贴图不会改变身份。改变几何、UV、槽位或模型分类可能产生新指纹。
2. 首次合并时按指纹排序分配编号。以后只有新指纹按序追加。每类编号跨分片连续，分片从 `_a` 开始，每片保留最多 128 个位置。暂时消失的模型保留原有编号和位置，重新出现时恢复。本次 ZIP 只包含本次仍在源数据中的模型。
3. 地图存档引用 `custom/<packId>/<id>`。显示名和 ZIP 文件的摘要可变。运行时无需安装索引文件。命令行可省略 `--pack-id`，提供时必须与生成的清单一致。
4. 不迁移此前未发行的编号。请按新规则重新生成中间数据和 ZIP，不要将旧测试包与新版混装。误删 registry 或切换到缺少历史索引的分支后，先从版本库恢复索引再发包。

在工程根目录执行以下命令。

```powershell
# 正常扫描、逐关切块、按主题合并并构建 Windows 包
python -B -X utf8 Tools/AbTileConvert/theme_export.py --group act14side --group act17side
# 仅用已有的场景中间数据重做合并。只覆盖缓存中存在的关卡，发布前核对 sourceScenes
python -B -X utf8 Tools/AbTileConvert/theme_export.py --group act14side --from-cache --no-bake
# 离线测试，使用临时索引
python -B -X utf8 Tools/AbTileConvert/test_skin_registry.py
```

可从每个主题分片的 `report.json` 查询 `sourceScenes` 和 `naming.names`，对照模型指纹与 ID。若导出中断留下 .lock 文件，先确认没有其他导出进程，再清理对应锁。分片失败时请检查日志后重试整组，勿仅分发成功的分片。

### 同名材质和模型去重

`PIPELINE=3` 支持场景自带材质与外部材质库共存。按原始材质名和属性、贴图内容区分变体，然后按最终模型指纹去重。日志里的 `MT_SecretRoom → MT_SecretRoom__v_…` 表示保留不同外观。相同原名和贴图槽位下的相同 PNG 只打包一次。

请将 `registry/*.json` 中新增的 `materialDefaults` 与模型编号一起保留。旧主题首次升级请使用完整章节执行常规导出，缓存会自动更新。已有片段缓存可以用 `--from-cache` 做离线验证，缺失或已被覆盖的贴图需要从源场景重转。详见[修复记录](DIAGNOSIS-场景自带材质导出失败.md)。

## 命名规则（2026-12-18）

前缀取**章节/活动的真实中文名**，不再用 `Flowersea` / `Treesea` 这类英文直译：

| 场景类型 | 前缀来源 | 例 |
|---|---|---|
| 活动关卡 | `activity_table.basicInfo[活动].name` | `level_act14side_01` → 风雪过境 |
| 主线关卡 | `zone_table.zones[zoneId].zoneNameSecond` | `level_main_08-17` → 怒号光明 |
| 肉鸽 | `roguelike_topic_table.topics[topic].name` | `level_rogue6_5-1` → 黑流树海 |
| 生息演算 | `act1sandbox` | `level_sandbox1_01` → 生息演算：沙中之火 |
| 危机合约 | `crisis_v2_table.seasonInfoDataMap` | `level_crisis_v2_01-01` → 浊燃作战 |

产物命名（`naming.py`）：

| 字段 | 格式 | 例 |
|---|---|---|
| `packId` | `theme_<groupId>_<主题>_<分片>` | `theme_rogue_6_flowersea_a`、`theme_main_8_bridge_a` |
| `id` | `<kind>_<NNN>` | `ground_001` |
| `name` | `Tile_<章节><主题>_<Kind>_<NNN>` | `Tile_Rogue6Flowersea_Ground_001` |
| `displayName` | `<章节/活动简称>·<主题中文>·<分类><NNN>` | `黑流树海·花海·低地001` |

刷新对照表：

```powershell
python -B -X utf8 Tools/AbTileConvert/stage_names.py --scan "<AB>/scenes"
python -B -X utf8 Tools/AbTileConvert/apply_catalog_names.py --apply   # 内置皮肤前缀覆盖
```

## 地图装置（Trap）不是地块

场地装置（危朽 / 崩解 / 赘生甲壳 / 摄影机…）由关卡 `predefines` / `runes` 运行时生成，**不在场景 AB 里**，
「场景切块」这条线扫不到，也不该按地块皮肤处理。统一入口见 [Docs/34 §11](../../Docs/开发者文档/34-原版AB模型与材质提取方案.md)：

- 模型/材质：`<AB>/arts/maps/common/trap/`（+ `arts/maps/<主题>/trap/`），包内地址 `dyn/arts/maps/common/trap/<名>/<名>.fbx`
- 特效 prefab：`<AB>/battle/prefabs/effects/trap.*.ab`
- 数据：`levels/<family>/<level>.json` 的 `predefines` / `runes`（`alias` = `trap_156_dsshell#1`）；肉鸽道具在 `roguelike_topic_table.details.<topic>.traps`

```powershell
python -B -X utf8 Tools/AbTileConvert/trap_index.py --find "shruin|dsshell|crfilm"
```

## 地图装置（Trap）模型提取

```powershell
python -B -X utf8 Tools/AbTileConvert/trap_index.py                    # 建索引（255 条）
python -B -X utf8 Tools/AbTileConvert/convert_trap.py --trap trap_156_dsshell --preview
python -B -X utf8 Tools/AbTileConvert/convert_trap.py --trap all      # 全量约 70 秒（242/254 成功）
```

- 只做 **3D 模型**；装置特效（`battle/prefabs/effects/trap.*.ab`）归 ArkFx，见 [Docs/24 §11](../../Docs/开发者文档/24-ArkFx系统现状与能力边界.md)。
- **匹配**：优先用 AssetBundle `m_Container` 里 `.../<trap>/<trap>.fbx` 的 PPtr 定位 GameObject，再退回父链名字匹配。
- **归一化**（`--no-normalize` 可关）：XZ 居中、底面贴 y=0、最长水平边缩到 1 格（官方装置原始尺寸从 0.4 到 700+ 不等）。
- **失败不建目录**：匹配不到 MeshRenderer 或材质解析不到就跳过并打印原因；单个别失败不影响整批。
- 全量：**252 / 254** 成功（2 个跳过）。
- 产物写到 `Library/SkinAudit/abtile-devices/<分组>/<装置名>/`，结构与地块一致，可直接 `bake.py` 打自定义包。
- 2026-12-18 起内置目录已重排：`DungeonTile/{Terrain,Devices,Shared}`（见 [Docs/29](../../Docs/开发者文档/29-地块皮肤资源索引.md)）。

## 一键工作台 `pack_studio.py`

给定原游戏安装目录，扫描本地可用的**关卡场景 AB**（按 `stage_names.json` 显示章节/活动中文名）与
**地图装置 AB**（按 `trap_index.json`），单选或批量选中后一键产出模拟器可用的皮肤包 zip。

```powershell
# GUI（Tkinter，双击列表选中，可多选）
python -B -X utf8 Tools/AbTileConvert/pack_studio.py

# 命令行
python -B -X utf8 Tools/AbTileConvert/pack_studio.py --list                 # 列出可选项
python -B -X utf8 Tools/AbTileConvert/pack_studio.py --list --kind device   # 只看装置
python -B -X utf8 Tools/AbTileConvert/pack_studio.py --flat --pick rogue6_5-1 --pick trap_156_dsshell
python -B -X utf8 Tools/AbTileConvert/pack_studio.py --all --kind scene --filter 第八章 --limit 3
python -B -X utf8 Tools/AbTileConvert/pack_studio.py --flat --pick a001_01 --no-bake   # 只出中间产物
```

- 列表默认**以章节/活动为粒度**（可归类的关卡聚合成一条）；未归类的关卡按关卡列出；装置按装置列出。
  GUI 勾「展开到关卡」、CLI 加 `--flat` 才展开成每一关；
- 选中章节/活动 → `theme_export.py` 扫该章节**全部关卡** → 按主题（`naming.theme`）去重 → 固定分片（首片 `_a`，每片最多 128 款）；
- 只依赖两处**名称映射配置**：`stage_names.json`（`stage_names.py` 生成）、`trap_index.json`（`trap_index.py` 生成）；
- 每个选中项：`convert.py`（场景）/ `convert_trap.py`（装置）→ `bake.py`（隔离工程 + Unity 批处理 + 校验）→ `Release/CustomTiles/<平台>/<活动名>-<主题名>[-NNN]-<win|android>.zip`；
- GUI 选项：打包成 zip（需 Unity）、同时安装到 StreamingAssets（Play 模式验证）、生成预览、含未映射场景；
- 转换后自动体检：若整图只判出 ground 或只判出 high，会提示用 `--high-threshold` 数字重试。

### ground/high 阈值（`--high-threshold`，默认 auto）

不同主题的地块厚度差别很大（肉鸽 0.15 / 0.45，a001 0.45 / 0.85），固定 `Y>0.30` 会把 0.45 厚的地图整张判成高台。
现在 `convert.py` 默认 `--high-threshold auto`：对命中家族的厚度做 1D 2-means 取两簇中点，两簇分不开时回退 0.30。
已验证：JT8-3 → 0.311（13/7 不变）、花海 → 0.306（17/16 不变）、a001_01 → 0.651（22 ground + 9 high）。

## 皮肤包安装器（`install_pack.py` / `SkinPackInstaller.exe`）

给玩家分发用：不依赖 Python 环境，把 zip 批量装进游戏的 `CustomizationModel/`。

```powershell
# 仓库里已有编译好的单文件 exe（约 8 MB）
Tools/AbTileConvert/SkinPackInstaller.exe a.zip b.zip         # 或把 zip 拖到 exe 上
Tools/AbTileConvert/SkinPackInstaller.exe --dir <zip 目录>     # 装目录下全部 zip
Tools/AbTileConvert/SkinPackInstaller.exe --list               # 已安装
Tools/AbTileConvert/SkinPackInstaller.exe --verify             # 校验 SHA-256
Tools/AbTileConvert/SkinPackInstaller.exe --uninstall <packId>
Tools/AbTileConvert/SkinPackInstaller.exe                      # 无参数：交互菜单

# 其它选项：--target <…/StreamingAssets/CustomizationModel> 指定完整路径；--force 覆盖同名包；--dry-run 只检查；
#           --streaming <zhou-master 根> 装到 Assets/StreamingAssets/CustomizationModel（Play 模式验证）
```

### 安装、覆盖和恢复

- 工程内的安装器默认写入 `Assets/StreamingAssets/CustomizationModel/`。分发时将 EXE 放到游戏可执行文件旁，自动定位唯一的 `<游戏名>_Data/StreamingAssets/CustomizationModel`。也可用 `--streaming <工程根>` 或 `--target <完整安装路径>`。退出游戏或停止 Play 再操作。SHA-256 只能验证完整性，请选择可信来源。
- 安装器只接受一个同名目录中的 `pack.json` 和 `tiles_<packId>.bundle`，校验清单版本 1、Windows 64 位平台、Unity 2021.3.39f1、1–128 个唯一模型 ID 和必填的 bundle SHA-256。整批先预检，再解到随机暂存目录并复核。预检失败不改动已装包，替换失败时按相反次序回滚。
- 同批重复包 ID 取修改时间最新的 ZIP。已安装同名包默认跳过，`--force` 或菜单第 6 项允许备份后覆盖。卸载时 `--force` 可跳过普通确认。使用 `--dry-run` 可预览安装、覆盖、卸载和分片清理，预演不创建安装目录。
- 覆盖、卸载、清理均要求目标是安装根下的直属目录，目录名、清单身份和实际文件校验一致。安装路径中的链接、Windows 目录联接、非标准包、损坏包及混有个人文件的目录均拒绝操作。允许 Unity 自动生成的两个文件对应的 `.meta`，覆盖时保留它们。花海和 OBJ 包请按各自的说明管理。
- 旧包保留在 `<工程根>/.skin-backups/<批次>/old/<包 ID>/`，Windows 玩家备份位于 `<游戏名>_Data/.skin-backups/`，避免随 StreamingAssets 进入构建。恢复时关闭游戏，将当前同名包移到别处，把备份中的完整包目录移回安装根并执行 `--verify`。备份不会自动过期。

### 主题分片清理

`theme_export.py` 完整扫描章节或活动、覆盖关卡表且全部烘焙成功后，为每个主题在 ZIP 旁写入 `theme_<…>.packset.json`。清单记录主题标识 `base`、本次全部分片及其 ZIP SHA-256（`packs`），以及注册表中本次已空的历史分片与模型 ID（`retired`）。离线缓存合并、缺关、仅转换或烘焙失败均不生成新清单。每次分发建议使用单独的目录，放入同批 ZIP 和对应清单。

```powershell
# 先预览待覆盖包和待移出的分片
Tools/AbTileConvert/SkinPackInstaller.exe --dir <本次发布目录> --force --prune --dry-run
# 核对后执行，清理有独立确认
Tools/AbTileConvert/SkinPackInstaller.exe --dir <本次发布目录> --force --prune
```

只有完整安装成功并且没有跳过的 ZIP 时，`--prune` 才会列出清单中明确退役、模型 ID 匹配的已装分片。确认后将它们移入备份。`--force` 不能代替这次确认。没有清单、缺片、混入不同批次或收到空输入时保留原分片。普通安装不依赖清单。单独移出指定包可用 `--uninstall <packId>`。

重新编译 exe（需要本机 Python + PyInstaller，脚本会自动安装）：

```powershell
Tools\AbTileConvert\build_installer.bat
```

## 脚本编译自检（`compile_check.py`）

改完 `Assets/Scripts` 下的 C# 后，**不用启动 Unity** 就能确认有没有编译错：

```bash
python Tools/AbTileConvert/compile_check.py        # 通过时 4 行「通过」，约 3 秒
python Tools/AbTileConvert/compile_check.py -v     # 连同 warning 一起打印
```

- 用 Unity 自带的 Roslyn（`Editor/Data/DotNetSdkRoslyn/csc.dll`），按 `Assembly-CSharp-firstpass → Assembly-CSharp
  → Assembly-CSharp-Editor-firstpass → Assembly-CSharp-Editor` 的顺序编译成临时 DLL；
- 源文件清单与引用路径读工程里 Unity 生成的 `*.csproj`，并按 csproj 出现过的目录 glob 补全新文件 / 剔除已删除文件
  （csproj 可能是上次刷新时生成的，新增脚本不必先让 Unity 刷新）；
- 源文件和引用有 500+ 项，命令行会被 Windows 撑爆（`WinError 206`），所以统一走 csc 的 `@响应文件`；
- 找不到 Unity 时设环境变量 `UNITY_DATA` 指向 `<Unity>/Editor/Data`；`COMPILE_CHECK_OUT` 可指定输出目录。

> 它只查「语法 / 类型 / 引用」，不跑 Unity 的资源导入与序列化，也不替代编辑器里的运行验证。
