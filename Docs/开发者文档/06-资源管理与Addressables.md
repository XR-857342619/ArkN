# 06 资源管理与 Addressables

> 文档同步版本：**v1.7.8**（2026-10-30）。Unity 2021.3.39f1 / Addressables **1.19.19**。

## 1. Addressables 配置

- 配置资产：`Assets/AddressableAssetsData/AddressableAssetSettings.asset`。
- 当前主要分组（条目数为快照）：

| 分组 | 条目数 | 说明 |
|---|---:|---|
| `Built In Data` | 2 | 内置资源 |
| `Common` | 2 | Spine Shader、影子贴图等公共资源 |
| `Default Local Group` | 1255 | 主力本地资源组（已从早期 2920 条目拆分） |
| `Effect` | 414 | 工程内特效预制体 |
| `3DModle_Mid` | 28 | 地编/场景中件 |
| `BGM` | 7 | 带 `BGM` 标签的音频资源，供地编下拉和地图 BGM 使用 |
| `SpineModle_Char` | 462 | 干员/召唤物 Spine |
| `SpineModle_Enemy` | 1714 | 敌人 Spine |
| `SpineModle_Token` | 58 | Token |
| `SpineModle_Trap` | 209 | 陷阱/装置 |
| `StandPic` | 110 | 立绘，按 `UnitData.StandPic` 动态增删 |

- 工具：菜单 **Tools → 重新标记**（`Assets/Editor/BuildEditor/BuildEditor.cs`）扫描 `PathHelper` 中定义的各资源目录，自动为资产创建/移动 Addressables 条目，并把地址设置为“无扩展名路径”。
- 附加 catalog：已随 R 版移交移除（原 `Init.Start()` 的 `extra_catalog.json` 加载与 `MergeCatalogTool` 均已删除）。外部资源扩展统一走 ArkFx 原版 AB 或地块皮肤包，热更数据走 `AppHotfixResPath`。
- Android/Windows 构建状态在 `Assets/AddressableAssetsData/<Platform>/addressables_content_state.bin`；每次出包前必须重新 Build Content。

## 2. PathHelper 资源路径约定

`Assets/Scripts/Helper/PathHelper.cs` 定义：

| 常量 | 路径 | 内容 |
|---|---|---|
| `DataPath` | `Assets/Bundles/Data/` | 配置 txt、地图 |
| `UIPath` | `Assets/Bundles/UI/` | FairyGUI 包与图集（36 个资源文件） |
| `SpritePath` | `Assets/Bundles/Image/` | 背景、头像（约 202 个资源文件） |
| `StandPicPath` | `Assets/Bundles/Image/StandPic/` | 干员立绘 |
| `UnitPath` | `Assets/Bundles/Units/` | 单位/装置/地块预制体（约 2474 个资源文件） |
| `BulletPath` | `Assets/Bundles/Bullet/` | 弹道预制体（当前仓库中该目录不存在，弹道仍主要走 `Units/Effect` 或运行时创建） |
| `EffectPath` | `Assets/Bundles/Effect/` | 工程内特效预制体（约 414 个资源文件） |
| `AudioPath` | `Assets/Bundles/Audio/` | BGM/音效（共 13 个文件：根目录 6 + `BGM/` 7） |
| `OtherPath` | `Assets/Bundles/Other/` | 地编网格、线条等（约 68 个资源文件） |
| `DungeonGridPath` | `Assets/Bundles/CustomizationModel/` | 肉鸽/地编地图块（约上千个文件） |

路径属性：

- `AppResPath` = `Application.streamingAssetsPath`
- `AppHotfixResPath`：移动端 `persistentDataPath/<productName>/`，否则同 `AppResPath`
- `MapResPath` / `ExcelResPath`：编辑器与真机分开
- `NormalizeAppPath`：斜杠统一、Android 缺 `/storage/emulated/0` 前缀补齐、相对路径转绝对
- `ExportLogPath`：导表/校验日志目录

## 3. 资源加载方式

### 3.1 Addressables

- UI 包：`Addressables.LoadAssetAsync<TextAsset>(PathHelper.UIPath + packageName + "_fui")`；`UIManager.LoadPackge` 失败时编辑器下回退 `AssetDatabase` 读 `_fui.bytes`。
- 数据：`Addressables.LoadAssetAsync<TextAsset>(PathHelper.DataPath + name)`（`Database.AddAsync` 的最终回退，address 不带扩展名）。
- 通用：`ResHelper.GetAsset<T>(path)`、`ResHelper.Prepare(index)`、`ResHelper.GetAddressesByLabelAsync(label, type)`（BGM 下拉）。
- 工程索引内的皮肤由 Addressables 加载。花海默认外置，`CustomizationModel` 在启动时将通过校验的模型挂到已知地址。完整内置主题优先。主目录的主题分组与共享依赖见[分包基准](30-地块皮肤分包与外部加载验证.md)。
- 自定义皮肤由 `CustomTileSkins` 读取本地 OBJ 或独立 AssetBundle，使用共享模板的副本。`SkinAddress` 中的 Custom 路径是虚拟地址，无需写入 Addressables。两条路线均通过 `GridSkinData.DestroySkinInstance` 清理实例。安装目录和发布方式见[地块皮肤制作与分发流程](33-地块皮肤制作与分发流程.md)。

### 3.2 本地文件

- `SaveHelper.LoadFile(fileName)`：从 `PathHelper.AppHotfixResPath` 读取 UTF-8 文本。
- `SaveHelper.LoadBaseFile(fileName)`：Addressables 读取地图/内置数据。
- `SaveHelper.LoadMap(fileName)`：玩家 `.map` 优先；Android 持久化路径优先，APK 内置 StreamingAssets 仅作回退。
- 热更配置数据：`Database.ResolveDataFiles` 优先扫描 `AppHotfixResPath/Data/<表名>/*.txt`，再由 `_index.txt` 定序。
- `ResHelper` 中部分资源使用 `AssetBundle.LoadFromFile` 回退（旧路径）。

### 3.3 路径优先级

- 移动平台：`persistentDataPath/<productName>/`（热更/玩家存档）优先，其次 StreamingAssets/Addressables。
- 编辑器：`Assets/Bundles/...` 直接通过 Addressables/AssetDatabase 加载。
- 首启复制：`StreamingAssetsCopyUtility` 按 `StreamingAssets/filelist.txt` 把初始资源复制到热更目录；`filelist.txt` 由 `Tools → 生成StreamingAssets文件列表` / `Tools/make_filelist.py` 生成。
- 地图：编辑器 `.txt` > 玩家 `.map` > 内置 Addressables。

## 4. Spine 资源

- 源文件：`Assets/Res/Spine/` 下按 `Enemy/`、`Unit/` 分类；单位 `Unit/char_<id>_<name>/front|back/`，敌人 `Enemy/enemy_<id>_<name>/`，召唤物/陷阱 `token_*`、`trap_*`。
- 图标/头像类资源当前以 UI 包为主：技能图标 → `Bundles/UI/SkillIcon`，装备图标 → `Bundles/UI/EquipIcon`，通用图集 → `Bundles/UI/Res`；外部本地头像走热更目录 `Icon/`（`ExtextureLoader` 统一加载）。
- `Assets/Res/Shader/`：自定义 Shader；ArkFx 还依赖原版 AB 内的 `Torappu/*` Shader（仅 D3D11/GLES3 变体，见 §5）。
- 运行时加载：
  - `SpineResourceManager` 通过 Addressables Locator 收集所有 Spine 资源 Key；
  - `SpineImportHelper` 从 `.atlas.txt + .png + .skel.bytes` 创建 `SkeletonDataAsset`，使用反射兼容 Spine 3.8 的二进制加载；
  - `Unit.CreateModel` 先查 `SpineData`：命中时按 `SpineData.UseAppHotfixResPath` 选择热更路径或相对路径加载；未命中才回退 `ResHelper.Instantiate(UnitPath + Model)`。
- 编辑器工具：菜单 **Tools → Spine移动信息**、**Tools → Spine转Prefab**（`Assets/Editor/SpineImportEditor.cs`）、**Spine 骨骼 dump**（`SpineBoneDump.cs`）。

## 5. ArkFx 原版特效包（重点）

ArkFx 把方舟客户端原版特效 AB 搬进工程，运行时通过 `ArkFxLoader` 加载。它与普通 Addressables 资源是两套体系：

```text
Assets/StreamingAssets/
├── arkfx/            Windows 版（621 个 .ab，约 311 MB，14665 prefab）
├── arkfx_android/    Android 版（596 个 .ab，约 264 MB，14734 prefab）
├── arkfx/fxparams.json         Windows 参数（9410 prefab / 17753 条）
├── arkfx_android/fxparams.json Android 参数（9461 prefab / 17777 条）
└── filelist.txt      只服务 Android 首启拷贝（固定排除 Windows 专用 arkfx/）
```

- `ArkFxLoader.AbFolder` 编译期选择：Android 非编辑器 → `arkfx_android`；其它 → `arkfx`。
- 加载来源优先级：`ArkFxLoader.PreferAbSource`（默认 true）为「原版 AB 优先」→ 先找原版 AB，找不到再回落工程内 `Assets/Bundles/Effect/`；设为 false 为「工程内优先」→ 先找工程内 prefab，工程内缺失同样回落原版 AB。开关由存档 `GameData.preferAbEffects` 持久化，主界面 `SwitchEffectsSource` 控制。
- 首次启动：Android 通过 `StreamingAssetsCopyUtility` 把当前平台 `arkfx*` 与 `fxparams.json` 复制到 `persistentDataPath`；`ArkFxBootstrap` 在 `BeforeSceneLoad` 尝试加载，`Init` 在复制完成后补一次 `LoadAll`。
- 构建钩子：`Assets/Editor/ArkFxBuildHook.cs` 在 `IPreprocessBuildWithReport` 把**非目标平台**目录移到 `Library/ArkFxBuildSwap/`，`IPostprocessBuildWithReport` 移回并重生成 `filelist.txt`；编辑器启动时自动恢复遗留状态。
- 生成命令（需本地有解包素材）：
  ```bash
  python Tools/arkfx_merge.py --all --force
  python Tools/dump_fx_params.py
  # Android 版见 24 文档 §7.4
  python Tools/make_filelist.py
  ```
- 校验：`Tools/verify_arkfx_ab.py`、`Tools/verify_effect_p0.py`、`Tools/verify_effect_p1.py`。

详见 [24-ArkFx系统现状与能力边界](24-ArkFx系统现状与能力边界.md)。

## 6. 资源打包与导出

- `Assets/Editor/BuildEditor/BuildEditor.cs`：`Tools/重新标记`。
- `Assets/Editor/BuildFileList.cs`：`Tools/生成StreamingAssets文件列表`。
- `Assets/Editor/ArkFxBuildHook.cs`：构建前后移走/恢复非当前平台 ArkFx 素材。
- `Assets/Scripts/Tool/ABExportTool.cs`：AssetBundle 导出工具。
- `Assets/Editor/BuildEditor/EditorResHelper.cs`：编辑器资源路径收集。
- 资源导出/下载工具（`Assets/Scripts/Tool/`）：
  - `StandPicDownLoadTool`：从 PRTS Wiki 抓取干员立绘；
  - `SpineDownLoadTool` / `EnemySpineDownloadTool` / `TokenDownloadTool`：抓取 Spine 资源；
  - `HalfDownLoadTool`：抓取半身像；
  - `ResourcesExportTool`：资源导出（含场景模式）。
- Catalog 合并/附加 catalog 工具（`MergeCatalogTool`、`merge_catalogs.ps1`、`generate_extra_catalog.ps1`、`branch1_extra_addresses.txt`）已随 R 版移交移除。

## 7. 资源开发注意

- 新增 `Assets/Bundles/` 下的资源后，需要执行 **Tools → 重新标记** 更新 Addressables 条目；新增 `BGM` 资源要打 `BGM` 标签。
- `StandPic` 分组会读取 `UnitData.StandPic` 动态增删条目：只有被配置引用的立绘才会标记进 Addressables。
- 不要提交 `Assets/StreamingAssets/`（已被 .gitignore 忽略）；ArkFx 素材需要本地生成，不入库。
- 资源路径大小写：Addressables 地址通常为无扩展名路径；`PathHelper` 中路径大小写要保持一致。
- 加载配置数据使用 `TextAsset.text`（要求 UTF-8）。当前 `Assets` 下 `.cs/.shader/.json/.txt/.md` 文本文件均要求 UTF-8 无 BOM。
- 外部本地贴图（头像/纹理）统一由 `Helper/ExtextureLoader.cs` 处理，带缓存、失效保护与失败占位图。
- Addressables 句柄：UI/数据/特效 Prefab 缓存仍在部分路径使用 `WaitForCompletion` 且未统一 `Release`，见 [09-代码问题清单](09-代码问题清单.md) P8/P12/O13 与 [15-特效系统优化方案](15-特效系统优化方案.md) §4。
