# ArknightR N 版（zhou-master）

> 明日方舟同人模拟器分支。基于 ArknightR 的 N 版继续开发，支持玩家地编、DIY 单位/技能、肉鸽玩法与部分原版特效还原。
>
> 当前代码快照：**v1.7.8**（`ed54cd190`，2026-10-30）
> 引擎：**Unity 2021.3.39f1**；资源：Addressables 1.19.19；UI：FairyGUI；骨骼：Spine 3.8

## 1. 项目简介

本项目是 ArknightR（最初由 **独钓寒江翎** 独立开发，**整合运动_w** 参与美术素材导入）的一个分支 **N 版**。原项目停止后，**糖浆** 继续维护约两年并于 2025/1 停止更新；本分支由 **X2r(None)** 与 **HJsama** 继续维护。

当前版本可以完整跑通：主界面 → 编队 → 地图/地编 → 固定步长战斗 → 结算，并包含地编器、DIY 编辑、肉鸽、原版 ArkFx 特效兼容层、地块皮肤笔刷、Android 工程适配等扩展。

## 2. 快速开始

1. 安装 **Unity 2021.3.39f1**（含 Windows Build Support；出 Android 包再装 Android Build Support）。
2. 用 Unity 打开仓库根目录，等待脚本编译与资源导入。
3. 打开 `Assets/Scenes/SampleScene.unity`，确认 `Init`、`UIManager`、`AudioManager` 等全局对象存在。
4. 首次运行前执行：
   - `Tools → 导出配置`（如 `Assets/Bundles/Data/*.txt` 需要重新生成）；
   - `Tools → 重新标记`（如新增/移动了 `Assets/Bundles/` 资源）；
   - `Tools → 生成StreamingAssets文件列表`（出 Android 包前必须）。
5. 需要原版 ArkFx 特效时，按 [ArkFx 文档](Docs/开发者文档/24-ArkFx系统现状与能力边界.md) 在本地生成 `Assets/StreamingAssets/arkfx` / `arkfx_android`。

> `Library/`、`Temp/`、`obj/`、`Logs/`、`Assets/StreamingAssets/` 等为生成目录，已被 `.gitignore` 忽略；克隆后需用 Unity 重新生成 `Library`。

## 3. 文档

**唯一文档入口：[Docs/README.md](Docs/README.md)**

推荐阅读顺序：

1. [项目现状与路线图](Docs/项目现状与路线图.md) —— 当前在做什么、长期工作与风险
2. [01-项目总览与目录结构](Docs/开发者文档/01-项目总览与目录结构.md)
3. [02-启动流程与数据流](Docs/开发者文档/02-启动流程与数据流.md)
4. [24-ArkFx系统现状与能力边界](Docs/开发者文档/24-ArkFx系统现状与能力边界.md)
5. [14-JsonSkill开发者文档](Docs/开发者文档/14-JsonSkill开发者文档.md)

其他常用：

- 改表/导表：[07-工具链与Excel导表](Docs/开发者文档/07-工具链与Excel导表.md)、[28-Excel配置字符串Id迁移与导表校验](Docs/开发者文档/28-Excel配置字符串Id迁移与导表校验.md)
- [地图皮肤制作与分发](Docs/开发者文档/33-地块皮肤制作与分发流程.md)涵盖花海与自定义包安装、JT8-3 自动生成、旧图恢复和发布检查。
- 地编/换皮：[05-地图与地编系统](Docs/开发者文档/05-地图与地编系统.md)、[25-地块皮肤笔刷系统](Docs/开发者文档/25-地块皮肤笔刷系统.md)
- 资源/打包：[06-资源管理与Addressables](Docs/开发者文档/06-资源管理与Addressables.md)
- Android：[Android移植可行性评估](Docs/Android移植可行性评估.md)
- 问题清单：[09-代码问题清单](Docs/开发者文档/09-代码问题清单.md)、[10-潜在Bug清单与修复记录](Docs/开发者文档/10-潜在Bug清单与修复记录.md)

## 4. 目录速览

```text
zhou-master/
├── Assets/
│   ├── AddressableAssetsData/  Addressables 配置与构建状态
│   ├── Bundles/                运行时资源（UI/Units/Effect/Data/Image/Audio/...）
│   ├── Editor/                 编辑器脚本（导表、打包、Spine、FairyGUI、DIY Schema）
│   ├── Plugins/                第三方插件（FairyGUI/Spine/Newtonsoft/Excel...）
│   ├── Res/                    源资源（Spine 骨骼、Shader、材质、地图源文件）
│   ├── Scenes/                 场景（SampleScene/Default/MapBuilder/Maps/...）
│   ├── Scripts/                游戏代码（约 498 个 C# 文件，全部在 Assembly-CSharp）
│   └── StreamingAssets/        首启复制到热更目录的初始资源（被 gitignore）
├── Excel/                      玩家 Excel 数据（Main/Test/一方通行/尊尼获加/Diy优胜）
├── Docs/                       项目文档（入口：Docs/README.md）
├── Docx/                       设计阶段/改表指南原始 docx
├── Tools/                      批量脚本（ArkFx 打包、导表迁移、filelist、ExcelConfigChecker）
├── UIProject/                  FairyGUI 工程源文件
├── ProjectSettings/            Unity 工程设置
└── Packages/                   Unity 包清单
```

## 5. 开发约定（摘要）

- 所有文本代码文件使用 **UTF-8（无 BOM）**。
- 项目无 asmdef，业务代码统一编译进 `Assembly-CSharp`；**不要随意新增 asmdef**，以免破坏反射工厂。
- 反射命名空间约定（`Type` 字符串 = 类名）：
  - 单位 → `Units`（`Core/Unit/Types/`）
  - 技能 → `Skills`（`Core/Skill/Types/`）
  - Buff → `Buffs`（`Core/Buff/Types/`）
  - 弹道 → `Bullets`（`Core/Bullet/Types/`）
  - 修饰器 → `Modifys`（`Core/Modify/Types/`）
- 战斗逻辑使用 `SystemConfig.DeltaTime`（1/60），不要用 `Time.deltaTime` 做数值计算（表现层除外）。
- 新增 `Assets/Bundles/` 资源后执行 `Tools → 重新标记`；出 Android 包前执行 `Tools → 生成StreamingAssets文件列表`。
- 用户 Excel / 热更数据 / 存档都在运行时写入 `PathHelper.AppHotfixResPath`（Android 为 `persistentDataPath/<productName>/`）。

## 6. 贡献者

**本分支开发者**

- X2r(None)
- HJsama

**其他贡献者**

- 一方通行：部分干员还原
- 尊尼获加：部分干员还原

## 7. 许可

见仓库根目录 `LICENSE`。项目使用“互联网获得素材”，仅供学习/研究，请勿用于商业用途。
