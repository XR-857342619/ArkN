# Android 移植与构建现状

> 工程：`zhou-master`（ArknightN / ArknightR N 版分支）
> 文档同步版本：**v1.7.8**（2026-10-30）
> 评估方式：ProjectSettings / Packages / Plugins / 资源管线 / 平台 API 静态审查 + 近期 Android 相关提交
> 结论：**工程侧硬阻塞已基本清除，已具备出 Android 包的条件；剩余工作集中在真机回归、签名/发布流程与性能/存储验证。**

---

## 1. 当前结论

- 运行时脚本已无 `UnityEditor` 引用；EPPlus / Roslyn / `System.Windows.Forms` 已排除 Android。
- Addressables 已构建过 Windows/Android 两套状态；出包前需重新 Build Content。
- 首启复制、Java/Android 路径、地图/配置/存档读取、ArkFx 双平台特效包均已适配。
- 地图皮肤笔刷已完成 Android 触摸/面板适配；高台地形重影问题已修。
- 尚未完成/需实测：真机首启复制、Spine 路径、ArkFx 内存/帧率、导表/读档、发布签名与 keystore。
- 当前 `bundleVersion = v1.7.1_Debug`，发布前必须同步版本号。

---

## 2. 工程概况

| 项 | 当前值 |
|---|---|
| Unity | **2021.3.39f1**（`ProjectSettings/ProjectVersion.txt`） |
| 产品名 | `ArknightN` |
| 包名 | **`com.None.ArknightN`**（Windows/Android 共用） |
| Android Bundle Version Code | 1 |
| 脚本后端 | **Mono**（`scriptingBackend Android: 0`） |
| API 兼容级别 | **.NET Standard 2.0**（`apiCompatibilityLevelPerPlatform Android: 3`） |
| minSdk / targetSdk | 22 / 自动（0） |
| 签名 | 未配置（`AndroidKeystoreName` 为空；调试可用 debug 签名，发布需 keystore） |
| 原生库 | 无 `.so/.aar/.jar` |
| Addressables | **1.19.19**；Windows/Android 两套 `addressables_content_state.bin` |
| 渲染管线 | Built-in；ArkFx shader 依赖 D3D11（Windows）/ GLES3 或 Vulkan（Android） |
| 运行时框架 | FairyGUI / Spine 3.8 / DOTween / Newtonsoft.Json / System.Linq.Dynamic.Core / A*（全部纯托管） |

---

## 3. 资源管线

### 3.1 Addressables

- 分组已细分为 `3DModle_Mid / BGM / Built In Data / Common / Default Local Group / Effect / SpineModle_Char / SpineModle_Enemy / SpineModle_Token / SpineModle_Trap / StandPic`。
- 每次出包前必须执行 **Window → Asset Management → Addressables → Groups → Build → New Build → Default Build Script**。
- 构建后 Addressables 产物会被自动清理到 `Library/com.unity.addressables/aa/<Platform>/`，再由 Player 构建放入 APK 的 `assets/aa/`；源目录 `Assets/StreamingAssets/aa/` 为空属正常。
- 附加 catalog 已随 R 版移交移除；启动流程不再加载 `extra_catalog.json`。

### 3.2 首启复制（StreamingAssets → persistentDataPath）

Android 上 `StreamingAssets` 是 APK 内 `jar:` URI，不是普通文件系统路径。工程使用：

```text
StreamingAssetsCopyUtility.CopyOnFirstLaunch()
  → 读取 StreamingAssets/filelist.txt（UnityWebRequest）
  → 逐个 UnityWebRequest 下载并写入 PathHelper.AppHotfixResPath
  → 全部成功才写 PlayerPrefs: FirstLaunchCopyDone_v{COPY_VERSION}
```

要点：

- `COPY_VERSION` 变更可强制已安装客户端重拷；当前为 2。
- 有文件失败时不标记完成，下次启动自动重试。
- 桌面/编辑器 `AppHotfixResPath == StreamingAssets`，直接跳过，不读清单。
- `filelist.txt` 由 `Tools → 生成StreamingAssets文件列表` 或 `Tools/make_filelist.py` 生成；`make_filelist.py` 固定排除 Windows 专用 `arkfx/`，
  并且**地图皮肤只收 `CustomizationModel/Android/`**（平铺在 `CustomizationModel/<packId>/` 的是 Windows 包，安卓读完也会因 `platform` 不符被丢掉）。

### 3.3 地图、配置、存档

- `PathHelper.AppHotfixResPath`：Android = `persistentDataPath/<productName>/`。
- `Database` 优先读 `persistentDataPath/.../Data/<表名>/*.txt` + `_index.txt`，回退 Addressables。
- 地图：编辑器 `.txt` > 玩家 `.map` > 内置 Addressables；`SaveHelper.LoadMap` 在 Android 优先持久化路径，APK 只作低频回退。
- 存档 `data.sav` 与导表日志都写入热更/持久化目录，避免安装目录只读问题。
- `PathHelper.NormalizeAppPath` 兼容存档中缺少 `/storage/emulated/0` 前缀的路径。

### 3.4 ArkFx 双平台特效包

- Windows：`Assets/StreamingAssets/arkfx/`（621 个 .ab，约 311 MB，14665 prefab）。
- Android：`Assets/StreamingAssets/arkfx_android/`（596 个 .ab，约 264 MB，14734 prefab）。
- **不能混用**：AssetBundle 的 `target_platform`、Shader 变体、贴图压缩三层都不同；混用会加载失败/全品红。
- `ArkFxLoader.AbFolder` 编译期选目录；`Init` 在首启复制完成后补一次 `LoadAll`。
- 构建钩子 `Assets/Editor/ArkFxBuildHook.cs` 在构建前把非目标平台目录移到 `Library/ArkFxBuildSwap/`，构建后移回；避免 Windows 素材打进 APK。
- 出 Android 包前：`python Tools/make_filelist.py` 生成仅含 `arkfx_android` 与 `CustomizationModel/Android/` 的清单；确认 `filelist.txt` 已包含 `arkfx_android` 全部 `.ab` / `fxparams.json` / `_manifest.json`，以及每个安卓皮肤包的 `pack.json` + `tiles_<packId>.bundle`。
- 皮肤包双平台：`bake.py --platform both`（或 `android`）逐平台起隔离 Unity 烘焙；产物名是
  `Release/CustomTiles/<平台>/<活动名>-<主题名>[-NNN]-<win|android>.zip`（如 `愚人号-goldboat-001-android.zip`），
  发布时**按 zip 内 `pack.json` 的 packId 清掉同包旧文件**（bundle 不是字节确定性的，同一包每次 sha 不同，不清理会越堆越多）。2026-12-19 跑过一次全量安卓烘焙并清理了重复/测试包：现在双端各 **51 个包**
  （49 个 `theme_*` + `act13d2_wild` + `devices_common_trap_156_dsshell`），Android bundle 合计 108.9 MiB、
  Windows 平铺 198.0 MiB（Android 约为 Windows 的 55%，贴图 ETC2/ETC_RGB4 vs BC7）。
  已删掉 4 个 old-scope 重复包（`act14side_kjerag`、`act17side_goldboat_a/b`、`act17side_lhouse`，与 `theme_*` 模型数完全相同）、
  1 个废弃包（`level_main_10-05`，源已消失、内容被 `theme_main_10_vta_a` 覆盖）和 Android 侧的 2 个早期试验包（`copper`、`jt83-substitute`）。

---

## 4. 平台 API / 插件风险

| 风险 | 状态 | 说明 |
|---|---|---|
| `UnityEditor` 运行时引用 | ✅ 已解决 | 运行时脚本无 `UnityEditor`；编辑器调用均在 `#if UNITY_EDITOR` |
| EPPlus / Roslyn / WinForms 混入 Android | ✅ 已解决 | 平台 meta `enabled=0` + `Exclude Android`；运行时无调用 |
| Addressables 产物未构建 | ✅ 可操作 | 出包前 New Build；确认 `aa/` 进入 APK |
| 地图读取用 `File.*` 读 StreamingAssets | ✅ 已优化 | 持久化路径优先，APK 仅回退 |
| Spine `File.Exists/ReadAllBytes` | 🟠 需真机确认 | `SpineData.UseAppHotfixResPath` 需按资源位置配置；首启复制后路径应存在 |
| 主菜单桌面 Excel 编辑功能 | 🟡 可接受 | Android 上列表为空但不崩；建议后续 Editor-only 化 |
| 高台地形重影 | ✅ 已修 | `DeviceDepthOnly` 被打包剥离导致；补 shader/变体后修复 |
| 皮肤笔刷触摸/面板 | ✅ 已适配 | 运行时面板自动缩放、触摸刷皮、拖动/滚动 |
| ArkFx 双平台 AB / shader | ✅ 工程侧完成 | 仍需真机验证 GLES3/Vulkan 与内存 |
| 签名 / keystore | ❌ 未完成 | 发布前配置；debug 可用自动签名 |
| 版本号 | ⚠️ 待同步 | `bundleVersion = v1.7.1_Debug`，发布前与 Git tag 对齐 |

---

## 5. 出包前检查清单

- [ ] Unity 2021.3.39f1 + Android Build Support（SDK/NDK/JDK）已安装。
- [ ] `bundleVersion` / `AndroidBundleVersionCode` 已更新。
- [ ] Addressables 已按 Android 目标 New Build。
- [ ] 本次不需要的平台素材已由 `ArkFxBuildHook` 移走（或确认 APK 内没有另一平台 `arkfx*`）。
- [ ] `StreamingAssets/filelist.txt` 已重新生成，且包含 `arkfx_android`、`fxparams.json`、`_manifest.json`、Data/Map/Spine/Icon 等。
- [ ] 首启复制完整（Console 无 Failed to copy；`FirstLaunchCopyDone_v2` 已写入）。
- [ ] 能进主界面、编队、战斗；能导表、读档、保存地图。
- [ ] ArkFx 特效可见/可动，连续释放 3 次无异常；两种特效来源切换正常。
- [ ] 地图皮肤在安卓上可刷、可保存、重启后仍在。
- [ ] 中低端机帧率/内存可接受；无 Addressables 句柄/实例持续增长。
- [ ] 发布签名 keystore 与包名一致。

---

## 6. 真机回归项目（建议一次跑完）

1. **冷启动**：首启复制进度/耗时；第二次启动跳过复制；断网/缺清单时的降级。
2. **数据**：内置数据加载、玩家 Excel 导出、`_index.txt` 顺序、重复 Id 被拦截。
3. **存档**：新存档、旧存档字段缺失、类改名后的 `JsonTypeBinder` 兜底。
4. **战斗**：固定种子战斗、暂停/倍速、结算、BGM 切换。
5. **地图**：绑定场景/动态建图、A* 寻路、皮肤笔刷、地图 BGM。
6. **Spine**：干员/敌人/召唤物/陷阱；`UseAppHotfixResPath` 两种路径。
7. **ArkFx**：Windows/Android 各自包；UV/延迟/发射器/池化；内存峰值。
8. **资源**：Addressables 首次加载、StandPic 动态分组。
9. **UI**：FairyGUI 包加载、分辨率适配、触摸拖拽。
10. **异常**：存储不足、文件损坏、缺少 AB、shader 不支持时的可读错误提示。

---

## 7. 长期工作与风险

| 方向 | 内容 |
|---|---|
| 发布流程 | keystore、CI/批处理打包、版本号自动同步、构建产物归档 |
| 体积优化 | ArkFx 双平台素材约 580 MB；构建钩子已避免双份进 APK，仍可评估异步 AB 读取/按需下载 |
| 性能 | 中低端机帧率、内存、GC；Addressables 句柄释放；特效对象池预热/距离剔除 |
| 兼容性 | GLES3/Vulkan shader 变体；不同 Android 版本/厂商 ROM 的存储权限 |
| iOS（未来） | 当前无 iOS 特效包；`ArkFxLoader.AbFolder` 与构建钩子需扩展，素材需重新解包 |
| 测试 | 真机自动化 smoke、固定种子战斗回归、崩溃日志采集 |

---

## 8. 相关文档

- [02-启动流程与数据流](开发者文档/02-启动流程与数据流.md)
- [06-资源管理与Addressables](开发者文档/06-资源管理与Addressables.md)
- [24-ArkFx系统现状与能力边界](开发者文档/24-ArkFx系统现状与能力边界.md)
- [25-地块皮肤笔刷系统](开发者文档/25-地块皮肤笔刷系统.md)
