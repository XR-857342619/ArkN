# 诊断：场景自带材质导致章节批量导出失败

> 受影响批次：`main_0`（黑暗时代·上，19 关）、`act2mainss`（离解复合，23 关）
> 报错原文：`ValueError: ground_001: 材质 ?3 不在 art.json 里`
> 本文记录：现象 → 定位方法 → 三层根因 → 解决方案候选 → 已落地改动 → 回归结果
> 相关：[README.md](README.md)（工具用法）、[34-原版AB模型与材质提取方案](../../Docs/开发者文档/34-原版AB模型与材质提取方案.md)

---

## 0. 结论摘要（TL;DR）

两个失败是**同一个根因**：这两个场景的瓦片材质**不在 `arts/maps` 材质库里**，而是**场景包自带**的材质
（同包内的 `CAB-xxx.sharedAssets` 序列化文件）。`MaterialLibrary` 只索引外部材质 AB，解析不到就退化成
`?<pathID>`，只在 `emit_bake` 最后一步才抛错，于是整章导出中断。

修掉这一层后，同一个场景继续暴露第二、三层问题：

| 层 | 问题 | 表现 |
|---|---|---|
| **1** | 场景自带材质解析不到（**这是报错的直接原因**） | `材质 ?3 不在 art.json 里` → 整章导出失败 |
| **1b** | 失败发生在写盘之后，坏缓存被当成"转换完成"反复复用 | 同一章**重跑也没用**，必须手动删缓存或改判定 |
| **2** | 场景自带材质没有 `arts/maps/<theme>/` 路径 → 主题判不出 | 包名 `theme_*_unknown_a`、显示名少一段、无法与同主题关卡合并 |
| **3** | 按名字推断主题后，与 `arts/maps` 同名材质**内容不同**，合并被拒 | `同主题出现同名异材质 MT_SecretRoom，不能按名称合并` |

**已修复**。两个章节都能按原主题合并。下文 §1–5 保留最初定位记录，当前方案与验收见 §6。

---

## 1. 现象（原始日志）

```
== 黑暗时代·上（main_0）：19 关
    level_main_00-01: 主题 chernobog_a，累计 3 个模型
  ✘ 章节导出失败: level_main_00-02: 转换失败
level_main_00-02.ab: blocks=180 kinds={'high': 89, 'ground': 23, 'multi': 23, 'decor': 45}
  命中家族: ['S_Ground_tiles_Qcity']
  ground/high 厚度分界: 0.3
  -> 15 块 -> 8 个模型 {'ground': 8}, 材质 []
  命名: packId=scene_level_main_00-02 | 前缀=黑暗时代·上 | 例: 0-2·低地004 / Tile_LevelMain0002_Ground_004
Traceback (most recent call last):
  ...
  File "Tools/AbTileConvert/emit_bake.py", line 72, in emit
    raise ValueError(f"{m['id']}: 材质 {s['material']} 不在 art.json 里")
ValueError: ground_001: 材质 ?3 不在 art.json 里
```

```
== 离解复合（act2mainss）：23 关
  ✘ 章节导出失败: level_main_15-17: 转换失败
level_main_15-17.ab: blocks=106 kinds={'ground': 43, 'high': 21, 'multi': 42}
  命中家族: ['S_playground_highB', 'S_playground_highA', 'S_playground_low']
  ground/high 厚度分界: 0.2925
  -> 47 块 -> 9 个模型 {'ground': 1, 'high': 8}, 材质 []
ValueError: ground_001: 材质 ?3 不在 art.json 里
```

两条日志的共同特征：**`材质 []`**（`art.json` 里一个材质都没写出来）＋材质名以 `?` 开头。

---

## 2. 定位方法（可复现）

### 2.1 找到场景 AB

```
D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows/
  scenes/obt/main/level_main_00-02/level_main_00-02.ab
  scenes/obt/main/level_main_15-17/level_main_15-17.ab
```

### 2.2 探针：看 MeshRenderer 到底引用了什么

```python
import sys; sys.path.insert(0, "Tools/AbTileConvert")
from collections import Counter
import abio, scene

AB = "D:/Program Files/Hypergryph Launcher/games/Arknights/Arknights_Data/StreamingAssets/AB/Windows"
env = abio.load(f"{AB}/scenes/obt/main/level_main_00-02/level_main_00-02.ab")
sd = scene.SceneData(env)

pairs = Counter()
for r in sd.renderers:
    for ptr in r["tree"].get("m_Materials", []):
        pairs[(int(ptr.get("m_FileID", 0)), int(ptr.get("m_PathID", 0)), len(r["externals"]))] += 1
print(pairs)

# 场景包里到底有哪些对象 / 哪些 Material
for o in env.objects:
    if o.type.name == "Material":
        tr = o.read_typetree()
        print(o.assets_file.name, o.path_id, tr.get("m_Name"), tr.get("m_Shader"), tr.get("m_ValidKeywords"))

# 各 serialized file 的 externals（m_FileID 就是这张表的 1-based 下标）
for bf in env.files.values():
    for name, sf in bf.files.items():
        print(name, [(e.path or "").split("/")[-1] for e in (getattr(sf, "externals", None) or [])])
```

### 2.3 观测结果

**`level_main_00-02.ab`**（180 blocks）

| 引用 | 指向 | 次数 |
|---|---|---|
| `m_FileID=2, m_PathID=3` | `externals[1] = CAB-dca5bf5cb9da57503086f6056afa83a2.sharedAssets`（**同包内**） | **176** |
| `m_FileID=3, m_PathID=-7346526536359987170` | 外部材质 AB | 3 |
| `m_FileID=3, m_PathID=5764088488296050897` | 外部材质 AB | 1 |
| `m_FileID=0, m_PathID=0` | 空引用（Unity 的"无材质"） | 1 |

- 该 sharedAssets 里有 **1 个 Material**：`pid=3 → MT_Qcity2`
  （`m_Shader = {m_FileID: 4, m_PathID: -8014961710185377972}`，externals 共 7 项）；
- 176/180 个 MeshRenderer 都用它 → 瓦片家族 `S_Ground_tiles_Qcity` 的 15 块全是这个材质；
- 序列化文件两个：`CAB-dca5…sharedAssets` 与 `CAB-dca5…`。

**`level_main_15-17.ab`**（106 blocks）

| 引用 | 指向 | 次数 |
|---|---|---|
| `m_FileID=2, m_PathID=3` | `externals[1] = CAB-35455ef0746dc81f51a4e64859876ef6.sharedAssets` | **100** |
| `m_FileID=2, m_PathID=4` | 同上 sharedAssets | 6 |
| `m_FileID=0, m_PathID=0` | 空引用 | 1 |
| `m_FileID=3, m_PathID=-7333536136406742878` | 外部材质 AB | 1 |

- 该 sharedAssets 里有 **2 个 Material**：
  `pid=3 → MT_SecretRoom`（`m_ValidKeywords = []`）、`pid=4 → MT_SecretRoom_common`（`['_ALPHAPREMULTIPLY_ON']`），
  两者 `m_Shader` 都是 `{m_FileID: 7, m_PathID: -8014961710185377972}`（externals 共 10 项）；
- 瓦片家族 `S_playground_low/highA/highB` 的 47 块用的就是 `MT_SecretRoom`。

---

## 3. 根因分析

### 3.1 第一层：材质解析不到（报错的直接原因）

Unity 的 `PPtr` 由 `m_FileID` + `m_PathID` 组成：`m_FileID == 0` 表示"同一序列化文件内"，
否则指向该文件 `externals` 表的第 `m_FileID` 项。这两个场景的瓦片材质 `m_FileID = 2`，指向的是
**同包内的 `.sharedAssets`**，而不是 `arts/maps/<主题>/res.*.ab` 那种外部材质库。

而 `MaterialLibrary` 的索引只覆盖外部库：

```python
# convert.py
lib = materials.MaterialLibrary(load_index(args.ab_root))   # 只扫 arts/maps + shaders
```

于是：

1. `load_index()` 生成的 `cab → ab 路径` 映射里**没有**场景自带 `.sharedAssets` 的 CAB；
2. `MaterialLibrary._load(cab)` → `pick_provider([])` → `None` → `material(cab, pid)` 返回 `None`；
3. `convert.build_models` 的兜底把槽位材质名写成 `?<pathID>` —— 即日志里的 `?3`：

   ```python
   info = lib.material(m["cab"], m["path_id"]) if m["cab"] else None
   names.append(info["name"] if info else f"?{m['path_id']}")
   ```
4. `export_art` 跳过解析不到的材质（`if info is None: continue`）→ `art.json` 为空（日志里 `材质 []`）；
5. `emit_bake` 校验 `s["material"] in {a["name"] for a in art}` 失败 →
   `ValueError: ground_001: 材质 ?3 不在 art.json 里` → 子进程非零退出 →
   `theme_export.ensure_converted` 判为 `章节导出失败: …: 转换失败`。

> 补充：`m_FileID = 0, m_PathID = 0` 是空引用（Unity 的"无材质"），**不是**本次报错的原因；
> 它落在非瓦片物体上（1 个），但属于同一类"材质名退化"风险，处理方式见 §4。

### 3.2 隐藏 bug：坏缓存被复用（为什么重跑没用）

失败发生在**报告、模型、`art.json` 全部写完之后**（`emit_bake` 是 `convert.main()` 的最后一步），
而 `theme_export.ensure_converted` 的缓存判定只比对元数据：

```python
if (meta["identityVersion"] == skin_registry.VERSION
        and meta["scenePath"] == str(ab.resolve())
        and meta["sceneSize"] == stat.st_size and meta["sceneMtime"] == stat.st_mtime_ns
        and meta["abRoot"] == str(Path(ab_root).resolve())
        and meta["thresholdRequest"] == threshold and not meta.get("autoExtend")
        and meta["family_regex"] == families.DEFAULT_TOKEN
        and meta["models"] == len(list((out / "models").glob("*.json")))):
    return out      # ← 坏结果也满足这些条件
```

→ 那份带 `?3` 的转换结果被当成"已完成"复用，**批量导出重跑多少次都会在同一处失败**，除非手工删掉
`Library/SkinAudit/abtile/<scene>/` 或改判定逻辑。

### 3.3 第二层：主题判不出来

`theme` 是从**材质所在 AB 的路径**反推的：

```python
naming.Namer.theme_of_path(path)   # .../arts/maps/map_flowersea/res.f25034.ab -> flowersea
```

场景自带材质（同包 `.sharedAssets`）没有这条路径 → `lib.index.get(cab)` 为空 → 主题投票为空 →
`theme = None/unknown`：

- 包名退化成 `theme_main_0_unknown_a` / `theme_act2mainss_unknown_a`；
- 显示名少一段：`0-2·低地011`（正常应为 `0-2·QcityCore·低地011` 这类）；
- 该场景不会和同主题的兄弟关卡合并进同一个包（等于凭空多出一个碎包）。

### 3.4 第三层：同名异材质冲突

给第二层加"按材质名对已知主题名做唯一匹配"的兜底后（`MT_Qcity2 → qcity_core`、`MT_SecretRoom → secretroom`）：

- `main_0` 立刻变好：`qcity_core`（8 模型）成为独立主题包，不再叫 `unknown`；
- 但 `act2mainss` 里 `level_main_15-17` 被并进 `secretroom` 桶，撞上同名材质：

| | `level_hard_15-03`（arts/maps 版） | `level_main_15-17`（场景自带版） |
|---|---|---|
| Shader | `CAB-2e7dfeac…`（HG/Kingdom 家族） | `CAB-96758617…`（Unity Standard） |
| Keywords | `HG_LIGHTMAP / _EMISSION / _METALLICGLOSSMAP / _NORMALMAP` | 无 |
| 贴图 | `_MainTex` `_BumpMap` `_EmissionMap` `_MetallicGlossMap` | **只有 `_MainTex`** |
| `_EmissionColor` | `(1,1,1,1)` | `(0,0,0,1)` |
| 额外属性 | `_BlendColor/_BloomThreshold/_Dither*` 等一批 | 无 |

两者只是**同名**，实质是两套不同材质（内嵌版明显是精简覆盖，缺法线/自发光/金属度贴图）。
`collect_theme_models` 的合并校验（同名必须内容完全一致）因此拒绝：

```
ValueError: level_main_15-17: 同主题出现同名异材质 MT_SecretRoom，不能按名称合并
```

> 这条校验本身是对的，不能硬合并；要解决只能给内嵌材质一个不同的名字，或明确改用 AB 版。

### 3.5 附带影响：模型指纹包含材质名 → 失败重试会消耗/跳号 ID

`tiles.model_id()` 的指纹是"几何 + `slots`（含材质名）"，而 `skin_registry.allocate()` 是
**append-only 且立即写盘**、发生在 `emit_bake` 之前。所以：

- 失败那次用 `?3` 算出的指纹已经占掉了 `ground_004..011`；
- 修好材质名后指纹变化 → 重新分配成新的编号（日志里"例: 0-2·低地004"变成"0-2·低地011"就是这个原因）；
- 对本次两例无实际损害（它们**从未成功导出过**，也没有地图引用这些 ID），但要知道：
  1. 修完流水线后，这类场景的模型 ID 会**跳号**（registry 里留下空洞，属正常追加语义）；
  2. 若某个场景曾经用错误的材质名成功导出过（理论上只有 `emit_bake` 通过才可能），
     那么修好后同一模型的指纹与 ID 都会变 → 旧地图引用会失效，需要重新导出并更新引用。

---

## 4. 解决方案候选

### 4.1 第一层（必须修）

| 编号 | 做法 | 评价 |
|---|---|---|
| **A1** ✅ 已实现 | 把**正在转换的场景 env** 登记进 `MaterialLibrary`（对象 + 该文件 externals），材质/贴图直接从场景 env 取 | 保真度最高、不动源数据；已验证两例都能转换成功 |
| A2 | 把 `scenes/**` 也纳入 `index_providers()` 扫描根，让 `index.get(cab)` 直接命中场景包 | 索引体积/建索引时间上升；CAB 名是 hash 一般不会撞 |
| A3 | 不改解析，只"快速失败 + 缓存失效"（不把 `?` 结果落盘复用） | 只让错误更清楚，不解决导出 |
| A4 | 未解析材质换白模占位 | 丢贴图，产出不可用，不建议 |

### 4.2 第二层（主题判定）

| 编号 | 做法 | 评价 |
|---|---|---|
| **B1** ✅ 已实现 | 场景自带材质按**名字**匹配已知主题名，**唯一命中才采用** | 自动、零维护；同名撞主题名时可能误归（概率低） |
| B2 | 按章节多数主题兜底 | 同章多主题时会归错（`act2mainss` 就有 corridor / secretroom / insideoriginium） |
| B3 | 保持 `unknown` | 最保守，代价是包名/显示名难看且不能合并 |
| B4 | 手工映射表（场景 stem / 材质名 → 主题） | 完全可控但要维护；可与 B1 组合做兜底 |

### 4.3 第三层（同名异材质）

| 编号 | 做法 | 评价 |
|---|---|---|
| **C1（推荐）** | 给**场景自带材质**统一加区分后缀（如 `MT_SecretRoom@scene` / `__local`），两个材质各自进 `art.json`，模型各引各的；贴图文件名同步带上新名字避免互相覆盖 | 保真、改动集中在 `build_models`/`export_art` |
| C2 | 同名且内容完全相同→合并；不同→再加后缀 | 即 C1 的退化形态 |
| C3 | 丢弃内嵌版，直接映射到 `arts/maps` 同名材质 | 简单，但画面会变（AB 版多法线/自发光/金属度贴图），需确认可接受 |
| C4 | 整个场景跳过、不进包 | 最省事，丢关卡 |

**推荐组合：A1 + B1 + C1**；若确认"内嵌材质只是精简覆盖、想要统一风格"，再用 C3 换 C1。

> 空引用材质（`m_FileID=0, m_PathID=0`）建议单独处理：给一个明确名字（如 `<none>`）并在
> `export_art` 写一个默认材质，或直接跳过带空引用的槽位——目前它只出现在非瓦片物体上，未触发报错。

---

## 5. 已落地的改动（当前工作区）

| 文件 | 改了什么 | 对应 |
|---|---|---|
| `materials.py` | 新增 `add_env(env)`：登记场景 env 里所有对象 + 每个序列化文件的 externals；`_externals()` 先查登记表、`_load()` 返回 `None` 时不再崩 | A1 |
| `convert.py` | `lib.add_env(sd.env)`；主题投票对"没有 `arts/maps` 路径"的材质用名字兜底 | A1 / B1 |
| `naming.py` | 新增 `Namer.theme_from_material_name()`：去 `MT_` / 尾号 / `_common` 等后缀后对已知主题名做**唯一**匹配 | B1 |
| `theme_export.py` | 新增 `materials_complete(out)` 内容级缓存校验（每个槽位材质必须能在 `art.json` 找到）；缓存比对加 `pipelineVersion`；失效时打印「缓存失效（材质未解析/内容不完整），重新转换」 | A3 |
| `skin_registry.py` | 新增 `PIPELINE = 2`（流水线版本，**不影响**模型身份 `VERSION`） | A3 |

### 5.1 验证记录

- `level_main_00-02`：`材质 ['MT_Qcity2']` → `bake.json -> 1 材质, 8 模型` ✅
- `level_main_15-17`：`材质 ['MT_SecretRoom']` → `bake.json -> 1 材质, 9 模型` ✅
- `main_0` 整套（`do_bake=False`）：**通过** → `chernobog_a`（47 模型）/ `theresa`（19）/ `qcity_core`（8，即 `00-02`）✅
- `act2mainss` 整套（`do_bake=False`）：23 关转换全过，合并阶段停在
  `level_main_15-17: 同主题出现同名异材质 MT_SecretRoom`（第三层，待定 C1/C3）

### 5.2 副作用（须知）

- `PIPELINE` 进缓存比对 → **下次批量导出会把所有场景重转一遍**（缓存一次性失效；实测 `main_0` + `act2mainss` 共 42 关约 1 分 40 秒）。
  以后改转换逻辑（材质/主题/切块）都只需把 `skin_registry.PIPELINE` +1，历史缓存自动失效。
- 模型 ID 跳号（见 §3.5）。

---

## 6. 修复结果（2026-12-19，PIPELINE 3）

采用 A1、B1 和 C1 的保真思路，并合并同名同内容的材质。保留 `level_main_15-17` 的 `secretroom` 归组。该关与 `level_hard_15-03` 的主贴图 PNG 摘要相同，实际使用的法线、自发光、金属度配置不同，适合归入同一主题并保留两种外观。归组是工具的推断，场景未声明官方主题。

- 单关按材质引用解析，支持同文件非空引用和同包 sharedAssets。只检查参与导出的槽位。缺失材质、空槽或无法解析的 Standard 贴图在登记 ID 之前报错，不生成占位材质。
- 单关和主题各自在去重前计算材质签名，输入为 Shader 引用、排序后的关键字、浮点与颜色属性、贴图槽、缩放偏移和 PNG 的 SHA-256。贴图路径、贴图 CAB 和路径 ID 不参与。相同原名与签名只保留一份。变体名为 `<原名>__v_<签名前16位>`。同原名、同槽、同 PNG 只写一份贴图。
- 原名首次分配优先给外部库版本，旧缓存缺来源时优先保留贴图槽更多的版本。分配结果作为 `materialDefaults` 和模型条目一起写入各自的 registry 文件，后续移除或恢复部分场景均不重新选主。初次升级尚无绑定的旧主题应先完整导出一次。
- 模型保留原始指纹 `sourceHash`，仅在采用变体名时结合最终槽位派生新指纹。原始 `MT_SecretRoom` 的 10 个编号保持不变。内嵌版的 9 个模型中有 4 个与外部版的旧指纹相同，提前按旧指纹合并会丢掉这 4 个。
- `PIPELINE=3` 触发常规导出时的一次重转，身份格式 `VERSION=1` 不变。显式 `--from-cache` 允许合并已有的有效中间数据。若旧缓存已经丢掉材质或同名贴图被覆盖，需从源场景重转。

| 验证项目 | 结果 |
|---|---|
| `main_0` 19 关 | `chernobog_a` 47、`theresa` 19、`qcity_core` 8，共 74 款 |
| `act2mainss` 23 关 | `corridor` 80、`secretroom` 19、`insideoriginium` 2，共 101 款 |
| Unity Windows 隔离烘焙 `theme_act2mainss_secretroom_a` | 9 项校验通过。读回 19 个 MeshRenderer，10 个使用 4 贴图版，9 个使用单贴图版。两版引用同一个主贴图对象，包内共 2 个 Material 和 4 个 Texture2D |

验证范围为上述两章的合并和冲突主题的 Windows 烘焙，未做全场景扫描或实机画面对照。诊断初期统计的 1532 个含 sharedAssets 的场景不能直接计为受影响场景。

---

## 7. 操作手册

```powershell
# 单场景转换（出 report/models/art/textures/bake.json）
python -B -X utf8 Tools/AbTileConvert/convert.py `
  --scene "<AB>/scenes/obt/main/level_main_00-02/level_main_00-02.ab" `
  --out Library/SkinAudit/abtile/level_main_00-02

# 整套导出（不带 Unity 烘焙，只到 bake.json；验收转换链路用这个最快）
python -B -X utf8 -c "import sys; sys.path.insert(0,'Tools/AbTileConvert'); import theme_export as te; print(te.export_group('main_0', do_bake=False, log=print))"

# 带 Unity 烘焙 + 出 zip
python -B -X utf8 Tools/AbTileConvert/theme_export.py --group main_0
```

**缓存怎么失效**：

- 正常情况：改 `skin_registry.PIPELINE` 后自动失效（推荐）；
- 临时：删 `Library/SkinAudit/abtile/<scene>/` 下的 `report.json`（或整个目录）；
- 判定现在还会做内容校验：`art.json` 里找不到某个模型槽位的材质 → 自动重转。

**常见日志对照**：

| 日志 | 含义 |
|---|---|
| `材质 ?3 不在 art.json 里` | 材质解析失败（多半是场景自带材质，检查 `MaterialLibrary.add_env` 是否覆盖） |
| `缓存失效（材质未解析/内容不完整），重新转换` | 缓存自检发现坏结果，正在重转（正常现象） |
| `同主题出现同名异材质 X，不能按名称合并` | 旧流水线报错。确认使用 PIPELINE 3，并检查变体分配日志 |
| `缺材质 X` | 模型槽位引用了 `art.json` 里没有的材质（同第一层，转换阶段没解析出来） |

---

## 8. 代码位置速查

| 位置 | 作用 |
|---|---|
| `material_variants.py` · `resolve` | 计算内容签名，分配材质名并共享贴图 |
| `materials.py` · `MaterialLibrary.add_env` | 把场景 AB 自身登记进材质库（A1） |
| `materials.py` · `_externals` | 解析 `m_FileID → CAB`（场景自带材质走 `_added_externals`） |
| `materials.py` · `material()` | 读 Material 的 shader/keywords/floats/colors/textures |
| `convert.py` · `build_models()` | 用已解析的材质槽和原始指纹区分模型变体 |
| `convert.py` · `export_art()` | 按槽位解析材质和贴图，校验通过后才分配模型 ID |
| `convert.py` · 主题投票 | 多个材质 CAB 时按使用次数选主题（B1 的名字兜底在这里） |
| `naming.py` · `theme_of_path` / `theme_from_material_name` | 主题判定（路径 / 材质名） |
| `theme_export.py` · `ensure_converted` / `materials_complete` | 转换缓存判定与内容自检 |
| `theme_export.py` · `collect_theme_models` | 先确定主题内的材质别名，再按最终指纹合并模型 |
| `emit_bake.py` · `emit()` | 最后一步：校验材质名都必须出现在 `art.json` 里 |
| `skin_registry.py` · `PIPELINE` / `allocate` | 流水线版本 / 身份编号（append-only，含指纹） |
