"""从 ArknightsGameData 生成「场景名 -> 章节/活动」对照表。

数据来源（zh_CN/gamedata）：
  excel/stage_table.json   stages[*].levelId（末段 = 场景文件名）、zoneId、code、name、stageType
  excel/zone_table.json    zones[zoneId].zoneNameFirst / zoneNameSecond（主线章节名等）
  excel/activity_table.json basicInfo[activityId].name（活动中文名）、zoneToActivity
  excel/roguelike_topic_table.json topics[topic].name + details[topic].stages[*].levelId（肉鸽各层）

输出 stage_names.json：
  {
    "level_main_08-17": {
      "scene": "level_main_08-17", "source": "stage",
      "groupId": "main_8", "groupName": "怒号光明", "groupFull": "第八章 怒号光明",
      "stageId": "main_08-17", "stageCode": "JT8-3", "stageName": "昂首，足践烈焰",
      "zoneId": "main_8", "activityId": null, "activityName": null
    }, ...
  }

用法：
    python -B -X utf8 Tools/AbTileConvert/stage_names.py --gamedata "D:/Documents/OpenBachelor/ArknightsGameData/zh_CN/gamedata"
    python -B -X utf8 Tools/AbTileConvert/stage_names.py --scan "<AB>/scenes"     # 覆盖率报告
"""
from __future__ import annotations

import argparse
import collections
import json
import os
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE / "stage_names.json"
DEFAULT_GAMEDATA = Path("D:/Documents/OpenBachelor/ArknightsGameData/zh_CN/gamedata")

# 少数活动/肉鸽名太长，给一个短前缀（显示名用）。没列出的用 groupName 原样。
SHORT_NAMES = {
    "rogue_1": "猩红孤钻",
    "rogue_2": "深蓝之树",
    "rogue_3": "银凇止境",
    "rogue_4": "无终奇语",
    "rogue_5": "界园志异",
    "rogue_6": "黑流树海",
}


def read_json(path):
    return json.loads(Path(path).read_text(encoding="utf-8"))


def scene_of_level_id(level_id):
    """`Obt/Main/level_main_08-17` -> `level_main_08-17`"""
    if not level_id:
        return None
    name = str(level_id).replace("\\", "/").rstrip("/").split("/")[-1]
    return name if name.startswith("level_") else None


def slug(text):
    return re.sub(r"[^a-z0-9]+", "_", str(text).lower()).strip("_")


def build(gamedata):
    gamedata = Path(gamedata)
    stages = read_json(gamedata / "excel/stage_table.json")["stages"]
    zones = read_json(gamedata / "excel/zone_table.json")["zones"]
    act = read_json(gamedata / "excel/activity_table.json")
    basic = act.get("basicInfo", {})
    zone_to_act = act.get("zoneToActivity", {})
    topics = read_json(gamedata / "excel/roguelike_topic_table.json")

    table = {}

    def put(scene, entry):
        if scene and scene not in table:
            table[scene] = entry

    # 1) 普通关卡（主线 / 活动 / 支线 / 常驻）
    for sid, st in stages.items():
        scene = scene_of_level_id(st.get("levelId"))
        if not scene:
            continue
        zone = zones.get(st.get("zoneId"), {})
        zone_name = " ".join(x for x in (zone.get("zoneNameFirst"), zone.get("zoneNameSecond")) if x)
        activity_id = st["stageId"].split("_")[0]
        activity = basic.get(activity_id)
        if activity is None:
            activity_id = zone_to_act.get(st.get("zoneId"))
            activity = basic.get(activity_id) if activity_id else None
        group_id = activity["id"] if activity else (st.get("zoneId") or "")
        group_name = (activity or {}).get("name") or zone.get("zoneNameSecond") or zone_name
        put(scene, dict(scene=scene, source="stage", stageId=st["stageId"], stageCode=st.get("code"),
                        stageName=st.get("name"), stageType=st.get("stageType"),
                        zoneId=st.get("zoneId"), zoneName=zone_name or None,
                        activityId=(activity or {}).get("id"), activityName=(activity or {}).get("name"),
                        groupId=group_id, groupName=group_name, groupFull=zone_name or group_name))

    # 2) 肉鸽（每个主题下的关卡）
    for topic, detail in (topics.get("details") or {}).items():
        name = (topics.get("topics", {}).get(topic) or {}).get("name") or topic
        meta = topics.get("topics", {}).get(topic) or {}
        for st_id, st in (detail.get("stages") or {}).items():
            scene = scene_of_level_id(st.get("levelId"))
            put(scene, dict(scene=scene, source="roguelike", stageId=st_id, stageCode=st.get("code"),
                            stageName=st.get("name"), stageType="ROGUELIKE",
                            zoneId=None, zoneName=None, activityId=topic, activityName=name,
                            groupId=topic, groupName=name, groupFull=name,
                            groupShort=SHORT_NAMES.get(topic, name),
                            topicStart=meta.get("startTime")))

    # 3) 生息演算（act1sandbox 等；场景名 level_sandbox<N>_<NN>）
    sandbox_name = (basic.get("act1sandbox") or {}).get("name") or "生息演算"
    for scene in ["level_sandbox1_%02d" % i for i in range(1, 200)]:
        put(scene, dict(scene=scene, source="sandbox", stageId=None, stageCode=None, stageName=None,
                        stageType="SANDBOX", zoneId=None, zoneName=None, activityId="act1sandbox",
                        activityName=sandbox_name, groupId="act1sandbox", groupName=sandbox_name,
                        groupFull=sandbox_name))

    # 4) 危机合约 v2（场景名 level_crisis_v2_<季>-<图>）
    try:
        seasons = read_json(gamedata / "excel/crisis_v2_table.json").get("seasonInfoDataMap", {})
    except FileNotFoundError:
        seasons = {}
    for sid, info in seasons.items():
        m = re.match(r"crisis_v2_season_(\d+)_(\d+)$", sid)
        if not m:
            continue
        season = int(m.group(1))
        name = info.get("name") or sid
        for i in range(1, 40):
            scene = "level_crisis_v2_%02d-%02d" % (season, i)
            put(scene, dict(scene=scene, source="crisis", stageId=None, stageCode=None, stageName=None,
                            stageType="CRISIS", zoneId=None, zoneName=None, activityId=sid,
                            activityName=name, groupId="crisis_v2_" + str(season), groupName=name,
                            groupFull=name))

    for entry in table.values():
        entry.setdefault("groupShort", SHORT_NAMES.get(entry.get("groupId", ""), entry.get("groupName")))
        entry["groupSlug"] = slug(entry.get("groupId") or entry.get("groupName") or "group")
    return table


def scan_scenes(table, scenes_root):
    """统计 scenes 目录下每个场景 AB 能匹配到多少。"""
    root = Path(scenes_root)
    names = []
    for dp, _dn, fn in os.walk(root):
        for f in fn:
            if f.endswith(".ab") and not f.startswith(("lightingdata", "lightmap", "reflectionprobe")):
                names.append(f[:-3])
    hit = [n for n in names if n in table]
    miss = sorted(set(names) - set(hit))
    groups = collections.Counter(table[n]["groupId"] for n in hit)
    return dict(total=len(names), matched=len(hit), missing=len(miss),
                missing_sample=miss[:15], groups=dict(groups.most_common(20)))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--gamedata", type=Path, default=DEFAULT_GAMEDATA)
    ap.add_argument("--out", type=Path, default=OUT)
    ap.add_argument("--scan", type=Path, help="场景 AB 根目录，跑覆盖率报告")
    args = ap.parse_args()

    table = build(args.gamedata)
    args.out.write_text(json.dumps(table, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{args.out}: {len(table)} 个场景; 分组 {len(set(e['groupId'] for e in table.values()))}")
    if args.scan:
        report = scan_scenes(table, args.scan)
        print(f"场景 AB {report['total']} 个，命中 {report['matched']}，未命中 {report['missing']}")
        if report["missing_sample"]:
            print("  未命中样例:", report["missing_sample"])
        print("  分组 top:", list(report["groups"].items())[:12])


if __name__ == "__main__":
    main()
