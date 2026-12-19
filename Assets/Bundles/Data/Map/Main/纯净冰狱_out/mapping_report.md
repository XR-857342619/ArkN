# 纯净冰狱 → 官服 level_spec 映射报告

- 源文件：`D:\UnityWork\zhou-master\Assets\Bundles\Data\Map\Main\纯净冰狱.txt`
- 地图尺寸：**15 列 × 9 行**（135 格）
- 宿主尺寸：12 列 × 8 行 → 尺寸不匹配（差 +3 列 / +1 行）
- 通行性判据：飞行单位全图可达；地面单位所有高台格不可达（zhou 的 CanMove 恒为 True，真正起作用的是 FarAttack=高台 + CanBuildUnit=可部署）
- 格子分类：
    - 可部署地面：50 格 → `tile_road`
    - 不可部署高台：44 格 → `tile_forbidden`
    - 不可部署地面：24 格 → `tile_floor`
    - 可部署高台：17 格 → `tile_wall`

## 布局（第 0 行 = 地图顶部）
```
r8  xxxxxxoxx.xxxxx
r7  oooo.WooooWxx.o
r6  xoooxWoWoW..Wox
r5  xoWWxooWoooooox
r4  x..x..x..xoWoWx
r3  o..W..W..Wooo.o
r2  o..ooWooWWooo.x
r1  x..ooooooxooo.o
r0  xxxxxxxxxxxxxxx
```

## 路线
- 共 43 条；被丢弃 0 条
    - `p1`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p2`：原始 3 点 → 起终点 + 1 个拐点检查点
    - `p3`：原始 3 点 → 起终点 + 1 个拐点检查点
    - `p4`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p5`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p6`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p7`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p8`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p9`：原始 2 点 → 起终点 + 0 个拐点检查点
    - `p10`：原始 2 点 → 起终点 + 0 个拐点检查点
    - ...... 其余 33 条略

## 波次
- 原始 WaveInfo 45 条 → 展开为 45 个 action

## 单位替换
- 波次里出现的单位类型：9 种
- 未映射到官服敌人的单位（按出现次数）：
    - `bountyhunt6` x 8
    - `flwitch2` x 6
    - `bountyhunt9` x 6
    - `frostnova4` x 5
    - `bountyhunt5` x 4
    - `frostnova2` x 4

## 数值覆盖
- UnitOvDatas 20 条 → 需转成 enemyDbRefs[].overwrittenData.attributes
- 注意：不要写 talentBlackboard（实测会让客户端 Failed to load level）

## 产物
- `D:\UnityWork\zhou-master\Assets\Bundles\Data\Map\Main\纯净冰狱_out\level_spec.json`