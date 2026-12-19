# P2.3 第一阶段 · JT8-3 独立地块皮肤

安装、绘制、分享地图和缺包恢复见[地块皮肤制作与分发流程](../../Docs/开发者文档/33-地块皮肤制作与分发流程.md)。

本工具只处理已验证的 `level_main_08-17` 场景布局。当前样例使用工作区提供的场景网格和程序生成的金属面板贴图，文件名含 `substitute`。场景里的两个材质引用指向外部 CAB；2026-12-17 已在客户端 AB 目录找到匹配的 `arts/maps/map_bridge/res.f0dc70.ab`（`MT_Bridge`、`MT_Bridge_Common` 的 pathID 与 `extract.py` 常量一致），`--resources` 可指向它，但原材质出包与实机对照尚未验收。可行性分析与分阶段计划见 [34-原版AB模型与材质提取方案](../../Docs/开发者文档/34-原版AB模型与材质提取方案.md)。

## 构建

在 zhou-master 根目录运行。Windows 需要安装 Unity 2021.3.39f1、目标平台模块和可运行 Ark4AI 的 Python 环境。Python 侧复用 `zhou_pipeline/akio.py` 及其 config.json 配置的 UnityPy 和网格解析器，另需 NumPy。默认路径见 [build.py](build.py)，可用 `--scene`、`--pipeline` 和 `--unity` 覆盖。场景支持项目 DAT 或其中的原始场景 AB。

以下三种输入方式任选其一。默认构建 Win64 和 Android。可加 `--target Win64` 或 `--target Android` 限定平台，加 `--prepare-only` 只准备工程和索引。

```powershell
python -B -X utf8 Tools/JT83/build.py --substitute
python -B -X utf8 Tools/JT83/build.py --art D:/Art/JT83
python -B -X utf8 Tools/JT83/build.py --resources D:/Art/JT83/res.f0dc70.ab
```

- `--substitute` 按场景 UV 区域绘制测试贴图。不会自动降级到该模式。
- `--art` 读取目录内的 `MT_Bridge.png` 和 `MT_Bridge_Common.png`。沿用模型原始 UV，第二张图的透明通道用于 Alpha Cutout。
- `--resources` 按 CAB 和 PathID 解析提供的材质 AB，要求主贴图本体也在这个 AB 内。支持常见主贴图字段、UV 缩放和偏移、基础颜色、金属度、光滑度与裁剪阈值，缺依赖直接报错。只做 Standard 映射，未复刻专用 Shader、光照贴图和环境特效。已用测试包验证材质和纹理解析，仍待匹配的源 AB 验证具体字段。

## 输出与安装

`Release/CustomTiles/<平台>/jt83-<素材模式>-<平台>-<摘要>.zip` 中只有 `jt83/pack.json` 和 `jt83/tiles_jt83.bundle`。把与运行平台对应的 ZIP 解压到 `Assets/StreamingAssets/CustomizationModel/`，确保得到 `CustomizationModel/jt83/pack.json`。重新启动编辑器，在自定义分类选择。各版本共用包 ID，切换时替换整个 jt83 目录，勿嵌套解压。换图不会改变模型 ID。缺包会回退基础地块，保留地图中的引用。

单独的 `jt83-materials-<素材模式>.zip` 内含可放入 Unity 项目的 `Assets/JT83Art`、配套 .meta、来源映射 `index.json` 和 `preview.png`。安装皮肤不需要此附件。预览按索引 ids 顺序从左到右排列，由 CPU 对网格和原始 PNG 做简化漫反射渲染，仅供检查 UV。编辑附件后需要重新打包才会更新游戏内的效果。

## 转换及验证

1. 从静态批次按每个 Renderer 的 firstSubMesh 和 subMeshCount 还原全部三角形与材质绑定。样例有 81 个实例，含 10 个双槽实例，共 91 个子网格、4,510 个三角形。保留法线、UV0 和绕序，转换为 Y 朝上、顶面为零、宽深各 1。按厚度大于 0.30 识别高台并统一高为 0.4。
2. 以局部顶点、法线、UV、索引和槽位计算模型 ID。样例得到 13 款地面与 7 款高台，保留方向及 UV 差异。同一套贴图由所有模型共享。
3. 在 `Library/SkinAudit/P23JT83-*` 生成隔离工程，调用现有 `CustomTilePack.Export`，校验清单、SHA-256、模型名、网格与材质贴图数量。无需更改主工程 Addressables。日志位于隔离工程的 `Win64.log` 和 `Android.log`。
4. 回归测试可将 [Jt83Check.cs](Jt83Check.cs) 复制到 zhou-master 测试副本的 Assets/Editor，把 Windows 包解压到副本根下的 Jt83Test，执行 Unity 参数 `-batchmode -nographics -quit -buildTarget Win64 -executeMethod Jt83Check.Run`。测试覆盖实例化、材质、尺寸、双槽绘制、存档、缺包重存和恢复。Android 只做资源包结构检查，尚未在设备上运行。
