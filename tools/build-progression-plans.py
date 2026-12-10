"""从配装表解码结果生成「开荒方案」数据文件 Data/progression-plans.json。

数据来源（按顺序）：
  1. work/progression-workbook-decoded.json —— decode-gear-workbook.mjs --progression 的产物，
     对应配装表里「以下为7.4零式配装」一节中类型为 开荒 / 推荐开荒 的行。
  2. work/progression-client-catalog.json —— 本机国服的装备、魔晶石和职业行 ID。

毕业方案（BIS）仍然由 work/write-gear-plans.py 维护，写 Data/gear-plans.json；
本脚本只产 Data/progression-plans.json，两者互不覆盖。

用法：
  python tools/build-progression-plans.py <包含解码数据的目录>

表里「坦克通用」「4H通用」两行只写了 WAR / WHM 的武器。这里按职业替换武器，
展开到同职能的其它职业；武器 ID 取自配装表所用的 asvel 物品库（775 装等「狂奔」系列），
对能直接对上原始行的职业会做一致性断言，避免手抄错号。
"""

import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
if len(sys.argv) != 2:
    raise SystemExit("用法：python tools/build-progression-plans.py <包含解码数据的目录>")
WORK = Path(sys.argv[1])
TARGET = REPO / "src/StaticRoster/Data/progression-plans.json"

# asvel 物品库里的部位编号 → 插件里的部位编号
SLOTS = {1: 0, 2: 1, 3: 2, 4: 3, 5: 4, 7: 6, 8: 7, 9: 8, 10: 9, 11: 10, 12: 11, 13: 0}

# 775 装等「狂奔」系列武器（歼殛战/格莱杨拉波尔），每个战斗职业一把；PLD 另有盾。
WEAPONS = {
    "PLD": 49482, "WAR": 49484, "DRK": 49492, "GNB": 49497,
    "MNK": 49483, "DRG": 49485, "NIN": 49491, "SAM": 49495, "RPR": 49499, "VPR": 49501,
    "BRD": 49486, "MCH": 49493, "DNC": 49498,
    "BLM": 49488, "SMN": 49489, "RDM": 49496, "PCT": 49502,
    "WHM": 49487, "SCH": 49490, "AST": 49494, "SGE": 49500,
}
SHIELDS = {"PLD": 49503}

# 表格里写成通用方案、需要按职业替换武器展开的行
SHARED = {
    ("坦克", "L12"): ["PLD", "DRK", "GNB"],
    ("治疗", "L12"): ["SCH", "AST", "SGE"],
}

REQUIRED_SLOTS = {0, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12}
MATERIA_STATS = {"CRT": 27, "DET": 44, "DHT": 22, "SKS": 45, "SPS": 46, "TEN": 19, "PIE": 6}


def load(name):
    return json.loads((WORK / name).read_text(encoding="utf8"))


rows = sorted(load("progression-workbook-decoded.json"), key=lambda row: row.get("type") != "推荐开荒")
catalog = load("progression-client-catalog.json")
jobs = catalog["Jobs"]
items = {item["id"]: item for item in catalog["Items"]}
materia_by_stat = {row["stat"]: row for row in catalog["Materia"] if any(row["names"])}


def row_items(row):
    """把一行的装备与镶嵌按部位铺开，重复戒指并到第二个戒指位。"""
    gear = {}
    materia = {}
    food = 0
    for piece in row["gears"]:
        item = items[piece["id"]]
        if item["slot"] == 0:
            assert not item["allowedJobs"] and not piece["materias"]
            food += 1
            continue
        slot = SLOTS[item["slot"]]
        if slot == 11 and slot in gear:
            slot = 12
        assert slot not in gear, (row["sheet"], row["cell"], slot)
        gear[slot] = int(item["id"])
        melds = []
        for meld in piece["materias"]:
            if meld is None:
                continue
            stat, grade = meld
            info = materia_by_stat[MATERIA_STATS[stat]]
            assert 1 <= grade <= len(info["names"]) and info["names"][grade - 1]
            melds.append({"Type": info["id"], "Grade": grade - 1})
        if melds:
            materia[slot] = melds
    assert food == 1, (row["sheet"], row["cell"], "food count", food)
    return gear, materia


def weapon_of(row):
    for piece in row["gears"]:
        item = piece.get("item")
        if item and SLOTS[item["slot"]] == 0:
            return item
    return None


def clean(text):
    return " ".join(str(text).split())


plans = []
coverage = {}

for row in rows:
    sheet, cell, job = row["sheet"], row["cell"], row["job"]
    base, materia = row_items(row)

    # 行内自带的「狂奔」武器必须和武器表一致，否则说明表抄错了；
    # 「点数武器」之类的变体本来就是另一把武器，不校验。
    actual = weapon_of(row)
    if actual and str(actual.get("name", "")).startswith("狂奔"):
        assert int(actual["id"]) == WEAPONS[job], (sheet, cell, job, actual["id"], WEAPONS[job])
    coverage[job] = coverage.get(job, 0) + 1

    targets = [(job, base)]
    for other in SHARED.get((sheet, cell), ()):
        swapped = dict(base)
        swapped[0] = WEAPONS[other]
        if other in SHIELDS:
            swapped[1] = SHIELDS[other]
        targets.append((other, swapped))
        coverage[other] = coverage.get(other, 0) + 1

    for plan_job, gear in targets:
        expected = set(REQUIRED_SLOTS) | ({1} if plan_job in SHIELDS else set())
        assert set(gear) == expected, (sheet, cell, plan_job, sorted(set(gear) ^ expected))
        for slot, item_id in gear.items():
            item = items[item_id]
            assert plan_job in item["allowedJobs"]
            assert SLOTS[item["slot"]] == (11 if slot == 12 else slot)
            assert 770 <= item["itemLevel"] <= 780
            maximum = 5 if item["advancedMelding"] else item["materiaSlots"]
            assert len(materia.get(slot, [])) <= maximum
            if item["advancedMelding"]:
                assert item["canBeHq"] and slot in materia
        name = clean(row.get("name") or plan_job)
        plans.append({
            "Id": f"cn-7.4-{plan_job.lower()}-{cell.lower()}",
            "Patch": "7.4零式",
            "JobId": jobs[plan_job],
            "Name": f'{name} · {float(row["gcd"]):.2f} GCD',
            "Source": row["source"],
            "Items": dict(sorted(gear.items())),
            "Materia": dict(sorted(materia.items())),
            "HighQualitySlots": sorted(
                slot for slot, item_id in gear.items() if items[item_id]["advancedMelding"]
            ),
        })

ids = [plan["Id"] for plan in plans]
assert len(set(ids)) == len(ids), "方案 Id 重复"

# 每个战斗职业都要有开荒方案，缺哪个直接报错，避免上线才发现
combat = [job for job in jobs if job not in ("BST",)]
missing = [job for job in combat if job not in coverage]
assert not missing, f"没有开荒方案：{missing}"

print(f"{len(plans)} 套开荒方案，覆盖 {len(coverage)} 个职业")
for job in combat:
    print(f"  {job:<4} {coverage[job]} 套")

lines = ["["]
for index, plan in enumerate(plans):
    lines.append("  {")
    entries = list(plan.items())
    for n, (key, value) in enumerate(entries):
        suffix = "," if n + 1 < len(entries) else ""
        lines.append(f'    "{key}": {json.dumps(value, ensure_ascii=False)}{suffix}')
    lines.append("  }" + ("," if index + 1 < len(plans) else ""))
lines.append("]")

text = "\n".join(lines) + "\n"
# JSON 里部位的键是字符串，比较前先把两边都过一遍序列化
assert json.loads(text) == json.loads(json.dumps(plans))
TARGET.write_text(text, encoding="utf8")
print(f"已写入 {TARGET.relative_to(REPO)}")
