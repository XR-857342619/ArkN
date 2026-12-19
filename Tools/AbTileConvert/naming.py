"""地块皮肤命名：按「场景 → 章节/活动」给皮肤套上内置风格的前缀。

规则（2026-12-18 定）：
  · 活动关卡 → **活动名称**做前缀（ArknightsGameData/excel/activity_table.json 的 name）
  · 主线关卡 → **主线章节名**做前缀（zone_table.json 的 zoneNameSecond，如「怒号光明」）
  · 肉鸽 / 生息演算 / 危机合约 → 对应主题/赛季名（roguelike_topic_table / activity / crisis_v2_table）

命名对齐内置风格 `Tile_<Theme>_<Kind>_<NNN>` / `<中文>·<分类><NNN>` / `<theme>_<kind>_<nnn>`：

    packId      = scene_<场景> 或 theme_<章节ID>_<主题>_<分片>
    id          = <kind>_<NNN>                        例：ground_001（包内唯一，游戏内 id = custom/<packId>/<id>）
    name        = Tile_<Group><Theme>_<Kind>_<NNN>    例：Tile_Rogue6Flowersea_Ground_001
    displayName = <章节/活动名>·<主题中文>·<分类><NNN>  例：黑流树海·花海·低地001；无主题中文时使用主题代号

主题（map_flowersea → flowersea）来自材质 AB 的路径 `arts/maps/<主题>/res.*.ab`；
主题中文名取自工程内置索引 TileSkinCatalog.json（花海/树海/金色森林/宇宙海/街道/葬礼/机关）。
"""
from __future__ import annotations

import json
import re
import skin_registry
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
STAGE_NAMES = HERE / "stage_names.json"
CATALOG = REPO / "Assets/Resources/TileSkinCatalog.json"

KIND_CN = {"ground": "低地", "high": "高台", "multi": "组合", "decor": "装饰",
           "Background": "背景", "Decor": "装饰", "Ground": "低地", "High": "高台",
           "Hole": "坑洞", "Gate": "门", "Decal": "贴花", "Multi": "组合",
           "Empty": "空白占位", "Effect": "光效挂点", "Model": "模型", "Environment": "环境"}

# 官方 map_* 主题目录 → 内置主题 token
THEME_TOKENS = {
    "flowersea": "Flowersea", "treesea": "Treesea", "goldnforest": "GoldenForest",
    "universesea": "Universesea", "latelanstreet": "Street", "latelanfuneral": "Funeral",
    "bridge": "Bridge",
}


def pascal(text):
    return "".join(part[:1].upper() + part[1:] for part in re.split(r"[^A-Za-z0-9]+", str(text)) if part)


def slug(text):
    return re.sub(r"[^a-z0-9]+", "_", str(text).lower()).strip("_")


class Namer:
    def __init__(self, stage_names=None, catalog=None):
        self.stages = stage_names if stage_names is not None else (
            json.loads(STAGE_NAMES.read_text(encoding="utf-8")) if STAGE_NAMES.exists() else {})
        self.theme_cn = {}
        if catalog is None and CATALOG.exists():
            catalog = json.loads(CATALOG.read_text(encoding="utf-8-sig")).get("entries", [])
        for entry in catalog or []:
            theme = entry.get("theme")
            name = entry.get("displayName", "")
            if not theme or theme in self.theme_cn or "·" not in name:
                continue
            parts = name.split("·")
            # 有 group 的条目显示名是 <章节/活动>·<主题中文>·<分类><NNN>；没有 group 的才是 <主题中文>·<分类>
            self.theme_cn[theme] = parts[1] if entry.get("group") and len(parts) > 2 else parts[0]

    # ---------- 场景 → 章节/活动 ----------
    def group_of(self, scene):
        """scene 可以是 `level_main_08-17` 或路径/文件名。"""
        stem = Path(str(scene)).name
        for suffix in (".ab", ".dat"):
            if stem.endswith(suffix):
                stem = stem[: -len(suffix)]
        info = self.stages.get(stem)
        if not info:
            return None
        return dict(scene=stem, groupId=info["groupId"], groupName=info["groupName"],
                    groupShort=info.get("groupShort") or info["groupName"],
                    groupSlug=info.get("groupSlug") or slug(info["groupId"]),
                    source=info.get("source"), stageCode=info.get("stageCode"),
                    stageName=info.get("stageName"), activityName=info.get("activityName"))

    # ---------- 主题 ----------
    @staticmethod
    def theme_of_path(path):
        """`.../arts/maps/map_flowersea/res.f25034.ab` -> `flowersea`"""
        parts = str(path).replace("\\", "/").split("/")
        for i, part in enumerate(parts):
            if part == "maps" and i + 1 < len(parts):
                return re.sub(r"^map_", "", parts[i + 1])
        return None

    @staticmethod
    def theme_from_material_name(name, known_themes):
        """场景自带材质名 → 主题。例：`MT_Qcity2` → `qcity_core`、`MT_SecretRoom_common` → `secretroom`。

        这类材质在场景里指向同包 `<CAB>.sharedAssets`，没有 arts/maps 路径可查（`theme_of_path` 拿不到），
        只能按名字去对已存在的主题名；**只有唯一命中才采用**，否则返回 None（不瞎猜）。
        """
        if not name or not known_themes:
            return None
        norm = re.sub(r"[^a-z0-9]+", "", str(name).lower())
        if norm.startswith("mt"):
            norm = norm[2:]
        for _ in range(2):                                  # 后缀和尾号可能叠着：Qcity2_common
            for suffix in ("commonasset", "common", "material", "mat"):
                if norm.endswith(suffix) and len(norm) > len(suffix):
                    norm = norm[:-len(suffix)]
            norm = re.sub(r"\d+$", "", norm)                # qcity2 -> qcity
        if not norm:
            return None
        if norm in known_themes:
            return norm
        hits = sorted({t for t in known_themes if t.startswith(norm) or norm.startswith(t)})
        return hits[0] if len(hits) == 1 else None

    def theme_names(self, theme):
        if not theme:
            return None, None
        token = THEME_TOKENS.get(theme) or pascal(theme)
        return token, self.theme_cn.get(token)

    # ---------- 组装 ----------
    def pack_id(self, scene, theme=None):
        return skin_registry.scope_key(("scene", scene))

    def skin_names(self, scene, theme, mid):
        """编号由索引分配，显示名调整不影响存档。"""
        group = self.group_of(scene)
        token, theme_cn = self.theme_names(theme)
        kind, nnn = mid.rsplit("_", 1)
        stage = (group or {}).get("stageCode") or scene
        display = [stage, theme_cn or token, KIND_CN.get(kind, kind) + nnn]
        name = f"Tile_{pascal(scene)}{token or ''}_{kind.capitalize()}_{nnn}"
        return name, "·".join(p for p in display if p)
