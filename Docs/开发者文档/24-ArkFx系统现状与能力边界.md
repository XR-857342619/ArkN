# 24 · ArkFx 系统现状与能力边界

> 文档同步版本：**v1.7.8**（2026-10-30）。适用工程：`zhou-master`（Unity 2021.3.39f1）。
> 本文是 ArkFx 的**唯一长期文档**：原 `21-改造规划`、`22-P0P1验收手册`、`26-P0回归修复`、`27-P1池化与参数管线` 的结论已合并到本文 §8~§10。
> 用途：接手维护时**第一份该读的文档**——它说明这套系统是什么、能做什么、做不到什么、怎么验收、下一步做什么。

---

## 0. 当前状态（v1.7.8）

| 项 | 状态 |
|---|---|
| P0 生命周期骨架 | ✅ 完成（`ArkFxBehaviour` / `ArkFxEffectHost` / `ArkFxTicker`） |
| P1 渲染层（UV 滚动/旋转） | ✅ 完成（速度 ×2、`mainTextureOffset`、`<name>_ST`、PropertyBlock 旋转） |
| P2 时间层（FxDelay） | ✅ 完成（`ArkFxTicker` 驱动，节点隐藏仍计时） |
| P3 发射器层 | ✅ 完成（OnPlay/OnFinish/Random/OnPlayEmitterIf 无条件版） |
| P4 挂点层 | ❌ **证伪取消**，继续用 `EffectData.BindPoint` 表驱动 |
| P1 池化/参数管线 | ✅ 完成（UV offset/ST/extraMaps 复位；未实现类 raw 参数存档） |
| Windows / Android 双平台包 | ✅ 完成（分目录 + 构建钩子） |
| 全量打包 | ✅ 621 包 / 约 311 MB / 14665 prefab（Windows）；Android 596 包 / 约 264 MB / 14734 prefab |
| 表内引用 | EffectData 343 → 命中 330；BulletData 57 → 命中 52 |
| 未实现替身 | `Switchable*`、`PauseEffectIf*`、`ColorModifier`、`FxLODSetting` 等（见 §5/§6） |

> 最近两轮（v1.7.7 / v1.7.8）主要修：UV 池化漂移、`OnFinishEmitter` 尾段、共享 prefab 重复挂 Effect、`EffectData.LifeTime` 默认值、`Effect.Play()` 时序、raw 参数多条目存档。详见 §8。

---

## 1. ArkFx 是什么

**一句话**：把「明日方舟客户端里的原版特效 AB」搬进本工程并跑起来的一套运行时兼容层。

方舟的 `battle/prefabs/effects/*.ab` 里的 prefab 有三个"离开方舟就跑不动"的问题：

1. 节点上挂的是 `Torappu.Fx.FxUVTweener` 这类**游戏本体程序集**里的 MonoBehaviour → 在本工程全是 `Missing Script`
2. 大量粒子是 `playOnAwake = false`，靠方舟的特效管理器手动 Play → 裸 `Instantiate` 出来是一堆静止的死模型
3. 自定义 shader（`Torappu/Particles/*`）读的是私有材质属性（`_UVTween` / `_Rotation0..3` / `<贴图>_ST`）

ArkFx 对这三件事逐条做替身。

---

## 2. 数据管线（离线 → 运行时）

```
D:\UnityWork\解包\Windows\battle\prefabs\effects\*.ab      ← 方舟原始包（570 个，LZ4AK 自定义压缩）
        │
        │  Tools/arkfx_merge.py
        │    1. 用 UnityPy + LZ4AK 补丁解开
        │    2. 按 EffectData/BulletData 表挑出用得到的包（75 个）
        │    3. 递归纳入发射器引用的子特效
        │    4. 解析并打包全部依赖（refs/fx/*、[uc]shaders.ab、anon 默认材质包…）
        │    5. 用「Unity 2021.2 兼容容器」重写（format 7 + 内联 blocksInfo + 16 字节对齐 + LZ4HC）
        ▼
Assets/StreamingAssets/arkfx/                     ← 101 个标准 AB（主包 76 + 依赖 25）
        ├── effects/*_lz4.ab                      1193 个 prefab
        ├── _deps/<8位hash>_lz4.ab
        ├── _manifest.json                        构建清单（prefab → 包）
        └── prefab清单.md

        │  Tools/dump_fx_params.py
        │    从 AB 内嵌 typetree 直接读出原版脚本的精确字段值
        ▼
Assets/StreamingAssets/arkfx/fxparams.json        ← 9410 个 prefab / 17753 条参数（2026-10-28）
```

> `StreamingAssets` 在 `.gitignore` 里，**这些产物需要本地跑脚本生成**。

---

## 3. 运行时架构

```
ArkFxBootstrap (RuntimeInitializeOnLoadMethod / BeforeSceneLoad)
  └─ ArkFxLoader.LoadAll(StreamingAssets/arkfx)
       ├─ 第一遍：依赖包（_deps、shader、<hash>_lz4.ab）
       ├─ 第二遍：主包
       └─ LoadParams()  读 fxparams.json

EffectManager.GetEffect(id) / BulletManager.Get(model)
  ├─ 先找工程内 Assets/Bundles/Effect/<name>（Addressables）
  ├─ 找不到 → ArkFxLoader.LoadPrefabByName(name)   ← AB 兜底
  │            └─ BakePrefab：ApplyFxParams / 缺脚本兜底 / 亮度 / 挂 ArkFxEffectHost
  └─ Pool.Spawn 实例化
       └─ ArkFxLoader.Kick(instance, name)
            └─ ArkFxEffectHost.Play()
                 ├─ 广播所有 ArkFxBehaviour.OnPlay()
                 └─ 把所有 ParticleSystem.Play(true)

每帧：
  ArkFxEffectHost.Update()     结束判定（粒子全灭 + 无组件在等待 → OnFinish）
  ArkFxTicker.Update()         驱动 FxDelay 这类"节点被隐藏后仍要计时"的组件
  各组件自身 Update/LateUpdate UV 滚动、旋转
```

### 组件一览

| 组件 | 对应原版类 | 职责 |
|---|---|---|
| `ArkFxBehaviour` | — | 替身组件基类（OnPlay/OnFinish/OnRecycle/IsBusy） |
| `ArkFxEffectHost` | `Effects.Effect` 骨架 | 生命周期宿主：统一驱动、结束判定、倍速/暂停/回收广播 |
| `ArkFxTicker` | 游戏全局调度器 | 不受激活状态影响的时钟（给 FxDelay 用） |
| `ArkFxUVTweenV6` | `Torappu.Fx.FxUVTweener` | UV 滚动 |
| `ArkFxUVTweenAdvanceV6` | `FxUVTweenerAdvance` | UV 滚动（循环/限时 + 额外贴图） |
| `ArkFxUVRotation` | `FxUVRotation` | UV 旋转（MaterialPropertyBlock） |
| `ArkFxDelay` | `FxDelay` | 节点延迟激活 |
| `ArkFxOnPlayEmitter` | `OnPlayEmitter` / `OnPlayEmitterIf` | 播放时发射子特效 |
| `ArkFxOnFinishEmitter` | `OnFinishEmitter` | 结束时发射 |
| `ArkFxRandomEmitter` | `RandomEmitter` | 范围内随机 + 间隔多发 |
| `ArkFxScriptStub` | 其余 26 类 | 类名 + 原始参数存档（不执行） |

---

## 4. 已实现的语义（全部有 IDA 反编译 + 真机实测双重证据）

| 类 | 关键语义 | 验证方式 |
|---|---|---|
| `FxUVTweener` | 速度 **×2**、写 `mainTextureOffset`、第二贴图写 `<名>_ST`、`protectMainUV` = 包裹到 `[0,1)`、`keepInitOffset` 读材质初值 | 实测 0.5 → 1.0/秒；有/无回绕形成正确反差 |
| `FxUVTweenerAdvance` | `tweenRepeat`(bool) 为真则无限循环并包裹，否则只跑 `tweenAnmTime` 秒；额外贴图列表 | 参数与 Diag 输出一致 |
| `FxUVRotation` | `MaterialPropertyBlock` + `_HG_UV_ROTATION`(float) + `_Rotation0..3`(矩阵 `(cos,-sin,sin,cos)`)，未启用写 IDENTITY | 实测 `(0,-1,1,0)` / `(1,0,0,1)` |
| `FxDelay` | 隐藏自身 GameObject，延时后重新激活；`IsBusy` 让宿主不误判结束 | 实测延迟 1 秒后弹出 |
| Emitters | 按名字加载子特效、随机/间隔/结束时发射、`clearWhenFinish` 清理 | `agoat2_skill_03_buff_01` 发射 5 个子特效 |

---

## 5. 能力边界（**重点**）

### 5.1 环境依赖

| 项 | 要求 | 说明 |
|---|---|---|
| Unity 版本 | **2021.3.39f1** | 素材包用该版本编译 shader；2021.2 下 196 个 shader 只有 2 个可用（全部品红） |
| 平台 | **PC / Android 均可**（Android 需走 persistentDataPath 拷贝，见 §7.1） | 见 §7.1 |
| 渲染管线 | Built-in | 方舟 shader 是 Built-in RP 编写 |
| 图形 API | D3D11 | 包内只有 D3D11 变体 |

### 5.2 功能覆盖

| 指标 | 数值 |
|---|---|
| 支持的 AB | **621 个（570 主包 + 51 依赖），311 MB** |
| 包内 prefab 总数 | **14665 个（方舟原版特效全量）** |
| 有参数驱动的 prefab | **9410 个（`fxparams.json`，17753 条参数；含 3928 条 raw 存档）** |
| 原版脚本类 | 34 种 / 2261 个实例 |
| **已实现替身** | **8 种 / 711 个实例（31.4%）** |
| 表内特效命中 | EffectData 343 → 330；BulletData 57 → 52 |

### 5.3 明确做不到的

| 项 | 原因 | 影响 |
|---|---|---|
| `SwitchableBackEffect` / `SwitchableRightEffect` / `SwitchableEffectByFaceDirection`（27） | 未实现 | 单位朝向不对时显示错误的左右/背向特效 |
| `PauseEffectIf*` 家族（29） | 未实现 | 该暂停的时候仍在播 |
| `ColorModifier`（11） | 未实现 | 颜色叠加缺失 |
| `FxLODSetting`（35） | 未实现 | 无低配降级 |
| `FollowMountPoint`（144） | **已证伪**：`_mountPointType` 非骨骼索引也非语义枚举，资产侧无法推导 | 由 `EffectData.BindPoint` 表驱动替代；8 个未填表的 prefab 需人工补 |
| `ParticleEffect`（1078） | 其 `DoPlay()` 实质只有 `particleSystem.Play(true)`，已被 `Kick` 覆盖 | 其 26 个字段里的"何时结束/命中处理"由 `EffectData.LifeTime` + `Effect.cs` 接管 |
| `OnPlayEmitterIf` 的条件判定 | 只实现了无条件发射 | 2 个实例可能在不该发射时发射 |
| 9 个引用不到的父特效 | 源资产里不存在（客户端版本差异） | 运行时打 Warning 跳过 |
| 18 个表内特效名 | 源包里没有（工程自建名） | 由工程内 Addressables 兜底 |

### 5.4 已知"看起来像 bug 但正常"的现象

| 现象 | 原因 |
|---|---|
| Console 大量 `The referenced script ... is missing!` | AB prefab 里是原版脚本，**这正是 ArkFx 存在的前提** |
| Console `Missing built-in guistyle ToolbarSeach*` | 编辑器 UI 皮肤噪音，打包后无 |
| Diag 里 `tex _XxxTex: <未赋值>` | 材质本来就没给该属性赋值（pathID=0），走 shader 默认值 |

---

## 6. 后续可优化清单（按价值排序）

### 6.1 高价值

| # | 项 | 实例数 | 说明 |
|---|---|---|---|
| 1 | `Switchable*` 家族 | 27 | 实现朝向切换：`_UpdateFace` 判定 + 切换子特效；需先解明 `SwitchableBackEffect.OnPlay/_UpdateFace` |
| 2 | `PauseEffectIf*` 家族 | 29 | 实现暂停条件；同时把 `ArkFxEffectHost.SetPaused` 接到战斗暂停 |
| 3 | 战斗暂停同步 | — | 目前宿主有 `SetPaused` 但没有调用方；战斗暂停时特效仍在播 |

### 6.2 中价值

| # | 项 | 实例数 | 说明 |
|---|---|---|---|
| 4 | `ColorModifier` | 11 | `_color` 叠加到所有 Renderer（raw 参数已存档，逻辑待实现） |
| 5 | `FxLODSetting` | 35 | 低配降级（`_disableObjects` / `_particleDetailsHookers`；raw 参数已存档，逻辑待实现） |
| 6 | 剥离 AB prefab 里的 Missing Script | — | 重打包时用 UnityPy 删掉原版 MonoBehaviour，可消除 Console 刷屏 |

### 6.3 低价值 / 可选

| # | 项 | 说明 |
|---|---|---|
| 7 | `ProjectileEffect`（98） | 弹道逻辑已由 `BulletManager` 接管，多半无需实现 |
| 8 | `FollowDirection`（70） | 朝向跟随，与 `EffectData.ForwordDirection` 部分重叠 |
| 9 | ~~安卓支持~~ | ✅ **已完成**（拷贝到 persistentDataPath，见 §7.1） |
| 10 | ~~全量打包~~ | ✅ **已完成**（621 包 / 311MB / 14665 prefab，见 §7.2） |

### 6.4 工程债

| # | 项 | 说明 |
|---|---|---|
| 11 | `StreamingAssets/arkfx` 未纳入版本管理 | 每人需本地跑 `arkfx_merge.py` + `dump_fx_params.py`（约 2 分钟） |
| 12 | Gitee 仓库超配额（1.17GB > 1GB） | 已改用 GitHub；如需回 Gitee 需 `git filter-repo` 清历史 |
| 13 | `fxparams.json` 与 AB 版本耦合 | 重新打包 AB 后必须重跑 dump，否则参数错位 |

---

## 7. 平台细节与维护速查

| 场景 | 操作 |
|---|---|
| 换了 Unity 版本 | 先跑 `Tools/ArkFx/4` 看 shader 是否 `supported` |
| 重新打包 AB | `python Tools/arkfx_merge.py --force` → `python Tools/dump_fx_params.py` |
| 特效看不见 | `Tools/ArkFx/2` 打印 Diag：看 `shader supported` / `材质 null` / `ParticleSystem isPlaying` |
| 特效不动 | 看 Diag 里 `[ArkFx]` 段有没有对应组件；`Tools/ArkFx/6` 采样 UV 偏移 |
| 子特效不出 | Diag 里 `已发射子特效=N`；Console 找 `子特效缺失` |
| 切回工程内特效 | `Tools/ArkFx/0`（PlayerPrefs 持久化） |

---

### 7.1 Android 适配（2026-10-26 完成）

### 为什么必须特殊处理

| | Addressables（extra catalog） | ArkFx（改造前） |
|---|---|---|
| 怎么发现包 | 读 `catalog.json`（`UnityWebRequest.Get`） | `Directory.GetFiles(dir, "*.ab", AllDirectories)` |
| 怎么加载包 | 本地文件走 `LoadFromFile`；`jar:`/`http` 走 **`UnityWebRequestAssetBundle`** | 直接 `AssetBundle.LoadFromFile(path)` |
| Android 上的 StreamingAssets | `jar:file:///data/app/…/base.apk!/assets/…`，**是 URI 不是文件系统路径** | ❌ 整段失效 |

**结论：差别不在"包在不在外部"，而在读取 API。**
Addressables 把读取抽象成 URL 请求，所以天生支持 APK 内路径；ArkFx 用的是纯文件系统 API。

### 采用的方案：首次启动拷贝到 persistentDataPath

工程里已有 `Assets/Scripts/StreamingAssetsCopyUtility.cs`
（把 `filelist.txt` 列出的文件用 `UnityWebRequest` 从 StreamingAssets 拷到 `PathHelper.AppHotfixResPath`），
直接复用。

| # | 改动 | 文件 |
|---|---|---|
| 1 | `AbDir` 改为 `Path.Combine(PathHelper.AppHotfixResPath, "arkfx")`<br>（桌面端 == StreamingAssets；移动端 == `persistentDataPath/<productName>/`） | `ArkFxLoader.cs` / `ArkFxBootstrap.cs` / `ArkFxSlot.cs` |
| 2 | 拷贝完成后补一次 `ArkFxLoader.LoadAll(AbDir)`<br>（`ArkFxBootstrap` 跑在 `BeforeSceneLoad`，首启时拷贝还没完成；`LoadAll` 幂等） | `Init.cs` §2.6 |
| 3 | 完成标记改为**版本化 key**（`FirstLaunchCopyDone_v2`）<br>AB 内容变更时把 `COPY_VERSION` +1 即可强制重拷 | `StreamingAssetsCopyUtility.cs` |
| 4 | 有文件拷贝失败时**不再标记完成**，下次启动自动重试 | 同上 |
| 5 | 移动端首启「目录不存在」的 Warning 降级为 Log | `ArkFxBootstrap.cs` |

### 前置条件

`Assets/StreamingAssets/filelist.txt` 必须包含 `arkfx` 下 **全部 101 个 .ab**（外加 `fxparams.json` / `_manifest.json` / `prefab清单.md`）。
由菜单 **`Tools/生成StreamingAssets文件列表`** 生成（当前 316 条，其中 arkfx 104 条）。

### 代价与约束

| 项 | 数值 / 说明 |
|---|---|
| APK 体积 | **+77 MB**（StreamingAssets 会打进包） |
| 设备存储 | **再 +77 MB**（persistentDataPath 副本），合计双份 |
| 首次启动 | 101 个 AB 逐个 `UnityWebRequest` 下载写盘，低端机可能数秒~十几秒 |
| 更新 AB 后 | 必须把 `StreamingAssetsCopyUtility.COPY_VERSION` +1，否则客户端仍用旧副本 |
| 内存 | 101 个包一次性 `LoadFromFile`（LZ4HC 压缩态映射），实测 PC 正常；低端机需观察 |

### 未采用的方案（记录备查）

**改为 `UnityWebRequestAssetBundle` 直接从 APK 读**：
省掉 77 MB 双份存储，但 `ArkFxLoader.LoadAll` / `LoadPrefabByName` 需要从同步改异步，
牵动 `EffectManager.GetEffect` / `BulletManager.Get` 的调用链（这两个目前是同步返回 prefab），改造量大。
若将来存储敏感，再评估。

---

### 7.2 全量打包 + AB 优先加载（2026-10-26）

### 为什么改

只按配置表挑包时有个死结：

> **没有任何途径知道原版有哪些特效名** —— 表里没有的名字不会被 `arkfx_merge.py` 打包，
> 于是"能用的特效数"永远等于表里已写的数量，不会增长。

所以改成 **「先全量入库，再用表挑选」**：

```
第 1 步：把所有原版包都打进 arkfx（用 prefab列表.txt 枚举出全部特效名）
第 2 步：想用哪个，就在 Excel 表里填它的 Prefab 名
```

> 另一个动机：`Extra catalog` 加载的另一个项目的 AB 包本质上也是在补特效。
> 如果 ArkFx 的特效足够全，就可以考虑把那个依赖整个砍掉。

### 现状

| 项 | 数值 |
|---|---|
| arkfx 包数 | 621（570 主包 + 51 依赖） |
| 体积 | **311 MB**（StreamingAssets 合计 333 MB） |
| 包内 prefab | **14665 个** |
| 有参数驱动 | 9410 个 / 17753 条（含 3928 条 raw 存档） |
| 表当前引用 | 398 个（380 在包内） |

### 新增产物：`prefab列表.txt`

`Assets/StreamingAssets/arkfx/prefab列表.txt` —— **14665 行，一行一个 prefab 名**，可直接 grep：
```
absin_attack_01_hit
absin_attack_01_hit_epoque#28
aglina_skill_02_start
...
```
另有 `prefab清单.md`（名字 → 所在 ab 包）和 `_manifest.json`（机器可读）。

### 加载优先级改为 AB 优先

```csharp
EffectManager.GetEffect(id):
    if (ArkFxLoader.PreferAbSource)          // 默认 true
        go = ArkFxLoader.LoadPrefabByName(config.Prefab);   // ① 先找原版 AB
    if (go == null)
        go = ResHelper.GetAsset<GameObject>(...);            // ② 再回落工程内
    if (go == null && !ArkFxLoader.PreferAbSource)           // ③ 「工程内优先」时反向兜底 AB
        go = ArkFxLoader.LoadPrefabByName(config.Prefab);
```

`BulletManager.Get` / `GetLine` 同步修改。菜单 0 文案改为「AB优先 ↔ 工程内优先」，
开关由存档 `GameData.preferAbEffects` 持久化（见下文）。

**为什么要索引**：全量 621 个包时，`LoadPrefabByName` 若逐个 `LoadAsset` 扫描会非常慢。
现在 `LoadAll` 时建一次 `短名 → 包` 索引（`GetAllAssetNames`），查找 O(1)；
并加了**负缓存**（确认不存在的名字不再全扫）。

### 使用方式：启用任意一个原版特效

```
1. 打开 Assets/StreamingAssets/arkfx/prefab列表.txt，搜到想要的 prefab 名
2. 在 Excel 的 EffectData 表加一行：Id=xxx, Prefab=<那个名字>
3. 导表 → 生成 Data/EffectData/*.txt
4. 让玩法（SkillData/BuffData）在合适时机调 GetEffect(该 Id)
```

**不需要重新打包 arkfx**（全量已在库里），也不需要重跑 `dump_fx_params.py`（参数已按 prefab 名全量导出）。

### 代价

| 项 | 数值 |
|---|---|
| StreamingAssets | 333 MB（原 94 MB → +239 MB） |
| APK | +311 MB |
| 设备存储（安卓拷贝） | 再 +333 MB |
| 首次启动拷贝（安卓） | 文件数 837，其中 621 个 .ab |
| 启动时 AB 注册 | 621 次 `LoadFromFile`（只读头，实测可接受） |
| 内存 | 索引约 14665 个字符串键 |

---

### 7.3 特效来源开关改为存档持久化（2026-10-26）

### 变更

`ArkFxLoader.PreferAbSource` 从 **PlayerPrefs** 改为 **游戏存档 `data.sav`**：

```csharp
public static bool PreferAbSource
{
    get { return GameData.Instance.preferAbEffects; }
    set
    {
        var gd = GameData.Instance;
        if (gd.preferAbEffects == value) return;
        gd.preferAbEffects = value;
        SaveHelper.SaveData();      // 立即落盘
    }
}
```

| 项 | 改动 |
|---|---|
| `GameData` | 新增字段 `public bool preferAbEffects = true;` |
| `ArkFxLoader` | 属性改为读写 `GameData`，移除 PlayerPrefs 键 `ArkFx.PreferAbSource` |
| 主界面设置面板 | 新增按钮 `SwitchEffectsSource` 的点击处理 + `Flush()` 回填状态 |
| 编辑器菜单 `Tools/ArkFx/0` | 同一个开关，文案改为"写入游戏存档" |

### UI 接线（`Assets/Scripts/UI/Main/UI_Main.cs`）

```csharp
// 点击
m_SwitchEffectsSource.onClick.Add(() => {
    ArkFxLoader.PreferAbSource = m_SwitchEffectsSource.selected;   // setter 内部写存档
    TipManager.Instance.ShowTip(m_SwitchEffectsSource.selected ? "特效来源：原版 AB 优先" : "特效来源：工程内优先");
});

// Flush() 里回填
m_SwitchEffectsSource.selected = ArkFxLoader.PreferAbSource;
```

### 注意

- `UseV6`（v5/v6 UV 实现切换）**仍留在 PlayerPrefs**，因为它只是开发期 A/B 用的调试开关，不属于玩家设置。
- `ArkFxBootstrap` 在 `BeforeSceneLoad` 执行，那时 `GameData` 还没 `Init`；
  但 `PreferAbSource` 只在"生成特效"时被读取，此时存档已加载，所以无需额外同步。
- 老存档里没有 `preferAbEffects` 字段 → Newtonsoft 用字段初值 `true`，即默认「AB 优先」，符合预期。

---

### 7.4 双平台特效包（Windows + Android，2026-10-27）

### 为什么必须两套

AssetBundle 是**平台相关**的，三层都会不匹配：

| 层 | Windows 版 | Android 版 |
|---|---|---|
| SerializedFile `target_platform` | `StandaloneWindows64` | `Android` |
| Shader 编译变体 | D3D11（`m_Platforms=[4]`） | GLES3 / Vulkan（`m_Platforms=[9,18]`） |
| 贴图压缩 | DXT / BC | ETC2 / ASTC |

任一不匹配都会导致：加载被拒 / `isSupported=false` 全品红 / 贴图花屏。
所以**不能只拿 Windows 版给安卓用**。

### 目录约定

```
Assets/StreamingAssets/
├── arkfx/            Windows 版（570 主包 + 51 依赖，311 MB，14665 prefab）
├── arkfx_android/    Android 版（570 主包 + 26 依赖，264 MB，14734 prefab）
└── filelist.txt      只服务安卓首启拷贝（固定排除 arkfx/，见下）
```

`ArkFxLoader.AbFolder` 编译期决定用哪个：

```csharp
public static string AbFolder
{
    get
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        return "arkfx_android";
#else
        return "arkfx";
#endif
    }
}
```

> ⚠️ 两套包的 **CAB 名完全相同**（同一份资源的不同平台构建），
> 放进同一个目录会互相覆盖，**必须分目录**，且运行时只加载其中一套。

### 安卓素材来源

安卓版来自对应版本客户端的 Android 解包：

```
D:\UnityWork\解包\effects_Android\     570 个 effects 包
D:\UnityWork\解包\Android\             依赖（扁平结构：[uc]shaders.ab / material.ab /
                                       sharedbattle.ab / shaders\ / texture\ / anon\）
```

验证结论（全量）：

| 项 | 结果 |
|---|---|
| 570 个包 | 全部 UnityFS format 8、引擎 **2021.3.39f1**（与工程同版本） |
| 压缩 | 全部 LZ4AK（`comp=3`），现有补丁可解 |
| `target_platform` | 全部 **Android** |
| 依赖 CAB | 需要 46 个，安卓依赖目录覆盖 **27 个**；核心 9 个（shaders/material/sharedbattle/texture×6）**全部齐全** |
| 未覆盖的 19 个 | 均为地图/建筑类边缘依赖，每个仅被 1~3 个包引用，不影响特效主体 |

### 生成命令

```bash
# Windows 版
python Tools/arkfx_merge.py --all --force

# Android 版
python Tools/arkfx_merge.py --all --force ^
  --src "D:\UnityWork\解包\effects_Android" ^
  --dep-root "D:\UnityWork\解包\Android" ^
  --out "Assets\StreamingAssets\arkfx_android" ^
  --series effects

# 参数导出（各自一份）
python Tools/dump_fx_params.py
python Tools/dump_fx_params.py --src "D:\UnityWork\解包\effects_Android" ^
  --manifest "Assets\StreamingAssets\arkfx_android\_manifest.json" ^
  --out "Assets\StreamingAssets\arkfx_android\fxparams.json"

# 生成 filelist（只影响安卓首启拷贝，固定排除 Windows 专用的 arkfx/）
python Tools/make_filelist.py
```

### 体积

| 目录 | 包数 | 体积 |
|---|---|---|
| `arkfx/` | 570 主包 + 51 依赖 | 311 MB（实测 316 MB） |
| `arkfx_android/` | 570 主包 + 26 依赖 | 264 MB |
| 合计 | — | **约 580 MB**（仓库已 gitignore，各自本地生成） |

### filelist 只服务安卓首启拷贝

```csharp
// Init.cs
#if UNITY_ANDROID
    await RunCopyOnFirstLaunch();     // 只有安卓会调
#endif
```
```csharp
// StreamingAssetsCopyUtility：桌面端直接跳过，连清单都不读
bool sameRoot = (AppHotfixResPath == streamingAssetsPath);
if (sameRoot) { MarkDone(); yield break; }
```

所以 **不需要分平台生成**：`make_filelist.py` 固定排除 Windows 专用的 `arkfx/`，
结果永远是安卓需要的那份（当前 **813 条，arkfx_android 600 条**）。

### ⚠️ 但 APK 体积是另一回事

`filelist.txt` 只控制**首启拷贝到 persistentDataPath 的内容**。
`StreamingAssets/` 下的**所有**文件仍会被打进 APK —— 包括 Windows 的 `arkfx/`（311 MB）。

| 目的 | 手段 |
|---|---|
| 减少首启拷贝 / 设备存储 | `make_filelist.py`（已排除 arkfx） |
| **减少 APK 体积** | 构建钩子 `ArkFxBuildHook`（自动移走另一平台目录，见 7.5） |

### 7.5 构建钩子：自动移走非当前平台素材（2026-10-28）

`Assets/Editor/ArkFxBuildHook.cs`

| 时机 | 行为 |
|---|---|
| `IPreprocessBuildWithReport` | 先把遗留状态恢复（上次构建异常中断的兜底），再把「非目标平台」那一套 `Directory.Move` 到 `Library/ArkFxBuildSwap/`，然后重新生成 `filelist.txt` |
| `IPostprocessBuildWithReport` | 无论构建成功/失败/取消，立刻移回原位并重生成 `filelist.txt` |
| `[InitializeOnLoadMethod]` | 编辑器启动时若存在 `Library/ArkFxBuildSwap/swapped.txt`，自动恢复（防止素材卡在临时目录里） |

- 移动的是**目录本身**（同盘 rename，瞬时），不是逐文件复制；实测 316 MB 目录移动 < 1 秒。
- `callbackOrder = 0`。
- 平台判定用 `report.summary.platform == BuildTarget.Android`：**Android → 移走 `arkfx/`；其它（含 Windows）→ 移走 `arkfx_android/`**。
- 如果目标平台要用的那套不存在，只 `LogWarning`，不阻断构建。

手动菜单：

| 菜单 | 用途 |
|---|---|
| `Tools/ArkFx/8. 手动移出非当前平台素材（演练用）` | 按 `EditorUserBuildSettings.activeBuildTarget` 移走另一套，可用来实测「打包后确实少 300 MB」 |
| `Tools/ArkFx/9. 恢复被移出的素材` | 手动恢复（正常情况不用，钩子会自己做） |

**实测验证（2026-10-28）**：手工模拟移动 `arkfx/`（316 MB）→ `Assets/StreamingAssets/` 只剩 `arkfx_android/` → 重新生成 filelist **仍为 813 条（arkfx_android=600）**，与移动前完全一致 → 移回后目录大小/包数不变。证明 filelist 生成规则与物理移动解耦，互不影响。

> 已知边界：只区分 Android / 非 Android。若将来要出 iOS 包，`ArkFxLoader.AbFolder`
> 与钩子的 keep/drop 判断都要再加分支（iOS 该用哪套素材目前无解，需要重新解 iOS 包）。

---

## 8. 版本演进与验收记录（合并自 21/22/26/27）

### 8.1 P0 生命周期骨架

- 新增 `ArkFxBehaviour`（`OnPlay/OnFinish/OnRecycle/IsBusy`）与 `ArkFxEffectHost`：
  - `Kick` 后统一广播 `OnPlay`，并 `ParticleSystem.Play(true)`；
  - 每帧判定“粒子全灭 + 无组件在等待” → `OnFinish`；
  - 提供 `SetPaused` / 倍速 / `Recycle` 广播。
- `ArkFxTicker` 是不受 `SetActive(false)` 影响的全局时钟，专给 `FxDelay` 用。

### 8.2 P1 渲染层验收（2026-10-26）

| 验证点 | 期望 | 结果 |
|---|---|---|
| 速度 ×2 | `xspeed=-0.5` → 约 -1.0/秒 | ✅ |
| 主贴图走 `mainTextureOffset` | `_MainTex_ST` 在变，无 `_UVTween` 写入 | ✅ |
| `keepInitOffset` | y 保持材质烘焙值 | ✅ |
| `protectMainUV` 回绕 | offset 包裹在 `[0,1)` | ✅ |
| 第二贴图 `<name>_ST` | z/w 按速度变化，x/y 不变 | ✅（Diag） |
| UV 旋转 | `_Rotation0=(0,-1,1,0)` / 单位矩阵 | ✅（Diag） |

过程中修掉：`ApplyMissingScriptFallback` 重复加 v6 组件导致 UV 速度叠加；`ArkFxDiag` 的 `:S2` 非法格式符；Diag 不打印 ArkFx 组件/生效 ST。

### 8.3 P2 FxDelay 验收（2026-10-26）

- `FxDelay` 在 `OnPlay` 上膛，隐藏根节点后由 `ArkFxTicker` 计时，到点 `Reveal()`。
- 不能照抄原版 `OnEnable` 里 `SetActive(false)`（会永久禁用 AB prefab 资产节点）；也不能用 `Invoke`（节点隐藏后自身不推进）。
- 验收发现两个叠加 bug：`LifeTime` 默认 0 导致一帧回池；`GetEffect` 先 Kick 后 Reset 导致 FxDelay 被重新激活。均已修。

### 8.4 P3 发射器验收（2026-10-26）

- `OnPlayEmitter` / `OnPlayEmitterIf` / `OnFinishEmitter` / `RandomEmitter` 已实现；`agoat2_skill_03_buff_01` 实测发射 5 个子特效。
- 发现的严重 bug：`fromAb` 是局部变量，prefab 进缓存后第二次起不再 Kick → 所有 ArkFx 组件收不到 OnPlay。修复为“prefab 上是否存在 `ArkFxEffectHost`”判定来源。
- **强制回归用例**：同一技能连续放两次/三次，第二次起行为必须与第一次一致。

### 8.5 P4 挂点层结论：证伪取消（2026-10-26）

- `FollowMountPoint._mountPointType` 既不是骨骼数组下标，也不是固定语义枚举；同一 `type=5` 在不同单位指向胯/左臂/头等不同部位。
- 因此无法从资产侧推导挂点，继续使用 `EffectData.BindPoint`；144 个实例中 136 个已填表，剩余 8 个直接补表即可。
- 原 P5「EffectData 12 → 6 字段简化」因此一并取消；`BindPoint`/`BoneFollow`/`ParentFollow` 继续保留。
- 保留成果：`Tools/ArkFx/7`、`7b` 骨骼索引 dump；`dump_fx_params.py` 支持 `FollowMountPoint` raw。

### 8.6 P1 池化与参数管线（2026-10-28）

- `ArkFxUVTweenV6` / `ArkFxUVTweenAdvanceV6`：首次 `Awake` 采集材质初始 offset/ST/extraMaps 快照；`OnRecycle()` 复位运行时状态与材质属性 → 池化复用不再漂移。
- `dump_fx_params.py` 新增 `RAW_CLASSES`，把 `Switchable*` / `PauseEffectIf*` / `ColorModifier` / `FxLODSetting` / `ProjectileEffect` / `FollowDirection` 等未实现类的 typetree 写入 `raw`。
- `ArkFxScriptStub` 支持同一节点多条 `entries` + `baked` 标记；`ArkFxLoader` 把 raw 存档到节点。
- 当前 raw 条数：Windows 3928 / Android 3946；`verify_effect_p1.py` 静态+数据检查通过。

### 8.7 P0 新旧生命周期对接修复（v1.7.1 / 2026-10-28）

| 问题 | 修复 |
|---|---|
| `EffectManager.GetEffect` / `BulletManager.Get` 在零位置、`Init()` 之前 Kick | 改由首次 `Effect.Play()` 启动 |
| `Effect.Play()` 无脑 `SetActive(true)` | ArkFx 来源不再强行激活，避免抵消 `FxDelay` |
| `EffectData.LifeTime` 被导表覆盖回 0 | 字段默认 `5f` + `ExcelClassFieldInitializers` |
| `OnFinishEmitter` 发射后同帧被 `clearWhenFinish` 清空 | 覆盖 `OnFinish()`，只发射不清理 |
| 同一 AB prefab 被多条 EffectData 引用时重复 `AddComponent<Effect>()` | `EffectManager` 判重 |
| `Effect.Awake` 只收集 active 粒子/拖尾 | 改为 `includeInactive = true` |

### 8.8 v1.7.7 / v1.7.8 补充

- v1.7.7：`ArkFxLoader` 参数应用、UV/池化、`ArkFxOnFinishEmitter`、`Effect` 生命周期进一步修正。
- v1.7.8：文档整合；配置校验/地图 BGM 等非 ArkFx 变更见 [项目现状与路线图](../项目现状与路线图.md)。

---

## 9. 验收与排障速查（合并自 22/26/27）

### 9.1 每次改动后的最小验收

1. **连放两次/三次**：同一技能连续释放，粒子、子特效、FxDelay、UV 相位一致。
2. **FxDelay**：含 `FxDelay` 的特效应在延迟后出现，而不是首帧出现/永久不出现。
3. **OnPlayEmitter**：子特效应在最终位置生成，不是世界原点。
4. **OnFinishEmitter**：尾段特效应存活，不被同帧清空。
5. **共享 prefab**：多条 EffectData 引用同一 prefab 时，实例上只有一个 `Effect` 组件。
6. **AB/工程内切换**：主界面 `SwitchEffectsSource` 两种来源都能正常播放。
7. **池化复用**：连续放 3 次以上，UV 起点不漂移、无上一轮粒子残留。

### 9.2 常见故障对照

| 现象 | 优先检查 |
|---|---|
| 特效全部品红 | Unity 版本是否 2021.3.39f1；AB 是否为对应平台；shader `isSupported`；`Tools/ArkFx/4` |
| AB 加载报容器/版本不兼容 | 是否用对应 Unity 版本重写过容器；跑 `python Tools/verify_arkfx_ab.py --ab-dir ... --header-only`；确认 format/引擎版本/压缩 |
| 日志里没有 fxparams / 参数全默认 | `fxparams.json` 是否随平台目录存在；`ArkFxLoader.LoadParams()` 是否执行；Android 首启是否复制 |
| 切换特效来源不生效 | `GameData.preferAbEffects` 是否写入存档；主界面 `m_SwitchEffectsSource` 是否回填；是否被旧 PlayerPrefs 逻辑覆盖 |
| 特效看不见 | `Tools/ArkFx/2` Diag：shader supported / 材质 null / ParticleSystem isPlaying / ArkFx 组件是否存在 |
| 特效不动 | Diag 是否有对应 UV/FxDelay 组件；`Tools/ArkFx/6` 采样 UV 偏移 |
| 子特效不出 | Diag 的 `已发射子特效=N`；Console 搜“子特效缺失”；AB 全量包里是否有该名字 |
| 第二次起失效 | 检查 prefab 缓存分支是否仍调用 Kick；用“prefab 上有 `ArkFxEffectHost`”判定来源 |
| 延迟被抵消 | `Effect.Play()` 是否对 ArkFx 实例 `SetActive(true)`；`ResetEffect` 与 `Kick` 顺序 |
| AB 包加载失败 | Android 是否已把 `arkfx_android` 拷到 persistentDataPath；`filelist.txt` 是否包含；`COPY_VERSION` 是否更新 |
| Console 大量 Missing Script | AB prefab 自带原版脚本，属正常；后续可在重打包时剥离 |

### 9.3 生成/更新素材

```bash
# Windows 全量
python Tools/arkfx_merge.py --all --force
python Tools/dump_fx_params.py

# Android 全量（示例，源路径按本机解包位置调整）
python Tools/arkfx_merge.py --all --force \
  --src "D:\UnityWork\解包\effects_Android" \
  --dep-root "D:\UnityWork\解包\Android" \
  --out "Assets\StreamingAssets\arkfx_android" \
  --series effects
python Tools/dump_fx_params.py --src "D:\UnityWork\解包\effects_Android" \
  --manifest "Assets\StreamingAssets\arkfx_android\_manifest.json" \
  --out "Assets\StreamingAssets\arkfx_android\fxparams.json"

# filelist（只服务 Android 首启拷贝，固定排除 Windows 专用 arkfx/）
python Tools/make_filelist.py
```

### 9.4 回滚

- 只回滚 UV 复位：还原 `ArkFxUVTweenV6.cs` / `ArkFxUVTweenAdvanceV6.cs`。
- 只回滚参数管线：还原 `dump_fx_params.py` / `ArkFxScriptStub.cs` / `ArkFxLoader.cs` 的 stub 分支并重导。
- 回滚数据：删除或重新生成 `Assets/StreamingAssets/arkfx*/fxparams.json`。
- 回滚整套 ArkFx：菜单 `Tools/ArkFx/0` 切回工程内优先，或移除 `ArkFxBootstrap`/`ArkFxLoader` 的调用。

---

## 10. 维护约定

- `fxparams.json` 与 AB 版本强耦合；**重打包后必须重跑 `dump_fx_params.py`**。
- 新增替身类时，先在 `Tools/arkfx_script_classes.json` / `dump_fx_params.py` 的 `SUPPORTED`/`RAW_CLASSES` 中登记，再实现 `ArkFxBehaviour` 子类。
- 任何组件都要考虑 `OnRecycle()`：对象池复用必须复位所有材质/UV/ST/粒子/计时状态。
- 不要修改 AB 内的原始资产；所有替换都在 `BakePrefab`/运行时实例上做。
- Android 与 Windows 的 AB 不能混用；`ArkFxLoader.AbFolder` 与 `ArkFxBuildHook` 必须保持一致。
- 文档变更请同时更新 [Docs/README.md](../README.md) 与 [目录](目录.md)。
- `Docs/开发者文档/arkfx_re/` 是反编译证据，当前被 `.gitignore` 排除（本地留存）；引用其结论时请在本文写清来源。

---

## 11. 待办：地图装置（Trap）特效（2026-12-18 登记）

`AbTileConvert` 只负责**地图装置的 3D 模型**（`arts/maps/common/trap/` → 见 [Docs/34 §11](34-原版AB模型与材质提取方案.md)）；
装置的**特效 / 粒子**部分由 ArkFx 负责，尚未接入，登记为待办。

### 11.1 资源入口

| 项 | 位置 |
|---|---|
| 装置特效 prefab | `<AB>/battle/prefabs/effects/trap.984751.ab`（单包：9626 GameObject / 6151 ParticleSystem / 1142 Material，例 `trap_326_shruin_Loop`） |
| 数据（装置实例） | `gamedata/levels/<family>/<level>.json` → `predefines` / `runes`，`alias` 形如 `trap_325_shruin#1`、`trap_156_dsshell#1` |
| 数据（肉鸽主动道具） | `excel/roguelike_topic_table.json` → `details.<topic>.traps`（`itemId → trapId`） |

### 11.2 待办项

1. **索引**：把 `battle/prefabs/effects/trap.*.ab` 纳入 `Tools/arkfx_merge.py` 的依赖图（目前只处理 `effects/*.ab` 主包，trap 包在 `battle/prefabs/`）。
2. **参数导出**：`dump_fx_params.py` 需要覆盖 trap 包里的脚本类（`Torappu.Battle.Effects.*`，与现有 effects 包同族，先跑一遍看未识别类）。
3. **命名对齐**：trap 特效的 prefab 名与装置模型名不同名（`trap_326_shruin_Loop` vs 模型 `trap_325_shrouin`/`skin_shruin_default`），
   需要一张「装置 id → 特效 prefab」对照，来源就是关卡 JSON 的 `alias` 与 `predefines`。
4. **验收**：进游戏在 rogue6 第六层 BOSS 关 / act34side 里确认装置特效的挂点与播放（与 `ArkFxEffectHost` 现有链路一致）。

> 与地块皮肤的分工：`AbTileConvert` 管「装置长什么样」（模型/材质/贴图），ArkFx 管「装置怎么动」（粒子/UV 动画/延迟）。
