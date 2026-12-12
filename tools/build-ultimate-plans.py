"""Build the curated Ultimate plans from decoded Excel shares and the CN item catalog."""

import json
from pathlib import Path
import sys

work = Path(sys.argv[1])
target = Path(__file__).resolve().parents[1] / 'src/StaticRoster/Data/ultimate-plans.json'
rows = json.loads((work / 'ultimate-workbook-decoded.json').read_text(encoding='utf-8'))
catalog = json.loads((work / 'ultimate-client-catalog.json').read_text(encoding='utf-8'))
items = {item['id']: item for item in catalog['Items']}
materia = {item['stat']: item for item in catalog['Materia'] if any(item['names'])}
stat_ids = {'CRT': 27, 'DET': 44, 'DHT': 22, 'SKS': 45, 'SPS': 46, 'TEN': 19, 'PIE': 6}
slots = {1: 0, 2: 1, 3: 2, 4: 3, 5: 4, 7: 6, 8: 7, 9: 8, 10: 9, 11: 10, 12: 11, 13: 0}
required = {0, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12}

# Explicit Excel rows. Shared-role labels keep the job encoded in the link.
# The two strings in each mapping give the baseline and advanced rows respectively.
selection = {
    '坦克': ('33 35 37', '32 34 36'),
    '治疗': ('61 62 66 67 75 79 80', '63 64 76'),
    '龙骑': ('34 38', '33 37'), '镰刀': ('35 36 42', '33 34 41'),
    '武僧': ('41 45', '39 44'), '武士': ('44 49', '43 47'),
    '蝰蛇': ('44 49', ''), '忍者': ('32 36', '31 35'), '机工': ('37 42', '35 41'),
    '诗人': ('', '44 45'), '画家': ('37 39', ''), '赤魔': ('', '36 37 42 45'),
    '召唤': ('', '32 35'), '黑魔': ('', '48 49 50 54 55 56 57'),
}
by_cell = {(row['sheet'], row['cell']): row for row in rows}


def create_plan(row, variant):
    job = row['job']
    gear, melds = {}, {}
    custom = {}
    food = None
    for piece in row['gears']:
        item = items[piece['id']]
        if item['slot'] == 0:
            assert food is None and not item['allowedJobs'] and not piece['materias'], (row['sheet'], row['cell'])
            food = item['id']
            continue
        assert job in item['allowedJobs'], (job, item)
        slot = slots[item['slot']]
        if slot == 11 and slot in gear:
            slot = 12
        assert slot not in gear
        gear[slot] = item['id']
        if piece.get('customStats'):
            custom[slot] = {stat_ids[stat]: value for stat, value in piece['customStats'].items() if value}
        for meld in piece['materias']:
            if meld is None:
                continue
            stat, grade = meld
            info = materia[stat_ids[stat]]
            assert 1 <= grade <= len(info['names']) and info['names'][grade - 1]
            melds.setdefault(slot, []).append({'Type': info['id'], 'Grade': grade - 1})
        assert len(melds.get(slot, [])) <= (5 if item['advancedMelding'] else item['materiaSlots'])
    assert set(gear) == required | ({1} if job == 'PLD' else set())
    duty = row['dutyId']
    assert duty in (788, 908)
    return {'DutyId': duty, 'Gear': {
        'Id': f"ultimate-{duty}-{job.lower()}-{row['cell'].lower()}", 'Patch': str(row['patch']),
        'JobId': catalog['Jobs'][job], 'Name': f"{row['gcd']} · {variant} · {row['cell']}",
        'Items': dict(sorted(gear.items())), 'Materia': dict(sorted(melds.items())), 'Source': row['source'],
    }, **({'CustomStats': custom} if custom else {}), **({'FoodItemId': food} if food else {})}


plans = []
for sheet, (baseline, advanced) in selection.items():
    for variant, chosen in [('参考', baseline), ('进阶', advanced)]:
        for cell in chosen.split():
            plans.append(create_plan(by_cell[sheet, f'L{cell}'], variant))
assert len({plan['Gear']['Id'] for plan in plans}) == len(plans)
target.write_text(json.dumps(plans, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
print(f'Wrote {len(plans)} plans across {len({plan["Gear"]["JobId"] for plan in plans})} jobs.')
