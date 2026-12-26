#!/usr/bin/env python3
"""
Format a Sts2Trainer benchmark run directory into a readable Chinese Markdown audit report.
Includes full floor-by-floor trace, localized Chinese names, ALL draft card choices with scores,
unused potions on high HP loss, and final boss/death turn summary.
"""
import argparse
import json
import os
import re
import sys

# Fallback Chinese localization map for IDs that may appear in older logs without inline Chinese titles
ENCOUNTER_CN = {
    "NIBBITS_WEAK": "噬骨幼兽(弱)",
    "NIBBITS_NORMAL": "噬骨幼兽",
    "SLIMES_WEAK": "史莱姆群(弱)",
    "SLIMES_NORMAL": "史莱姆群",
    "FUZZY_WURM_CRAWLER_WEAK": "毛绒蠕虫(弱)",
    "SHRINKER_BEETLE_WEAK": "缩体甲虫(弱)",
    "OVERGROWTH_CRAWLERS": "丛林爬行虫",
    "INKLETS_NORMAL": "墨灵",
    "MAWLER_NORMAL": "大颚兽",
    "CUBEX_CONSTRUCT_NORMAL": "立方构装体",
    "SNAPPING_JAXFRUIT_NORMAL": "咬人果",
    "BYRDONIS_ELITE": "鸟龙精英",
    "BYGONE_EFFIGY_ELITE": "古旧雕像精英",
    "PHROG_PARASITE_ELITE": "寄生蛙精英",
    "VANTOM_BOSS": "墨影幻灵Boss",
    "THE_KIN_BOSS": "宗族Boss",
    "CEREMONIAL_BEAST_BOSS": "仪式巨兽Boss",
    "WATERFALL_GIANT_BOSS": "瀑布巨人Boss",
    "SOUL_FYSH_BOSS": "灵魂异鱼Boss",
    "LAGAVULIN_MATRIARCH_BOSS": "乐嘉母体Boss",
    "EXOSKELETONS_WEAK": "外骨骼虫(弱)",
    "EXOSKELETONS_NORMAL": "外骨骼虫",
    "THIEVING_HOPPER_WEAK": "窃贼蝗虫(弱)",
    "TUNNELER_WEAK": "掘地虫(弱)",
    "BOWLBUGS_WEAK": "盛碗虫(弱)",
    "BOWLBUGS_NORMAL": "盛碗虫",
    "MYTES_NORMAL": "螨虫群",
    "OVICOPTER_NORMAL": "产卵直升虫",
    "CHOMPERS_NORMAL": "啃咬虫",
    "HUNTER_KILLER_NORMAL": "捕猎杀手",
    "SPINY_TOAD_NORMAL": "刺蟾蜍",
    "SLUMBERING_BEETLE_NORMAL": "熟睡派对",
    "ENTOMANCER_ELITE": "蜂群术士精英",
    "DECIMILLIPEDE_ELITE": "巨型蜈蚣精英",
    "INFESTED_PRISMS_ELITE": "寄生棱柱精英",
    "KAISER_CRAB_BOSS": "帝皇蟹Boss",
    "KNOWLEDGE_DEMON_BOSS": "知识恶魔Boss",
    "SCROLLS_OF_BITING_WEAK": "啃咬卷轴(弱)",
    "SCROLLS_OF_BITING_NORMAL": "啃咬卷轴",
    "TURRET_OPERATOR_WEAK": "炮台操作员(弱)",
    "DEVOTED_SCULPTOR_WEAK": "虔诚雕匠(弱)",
    "CONSTRUCT_MENAGERIE_NORMAL": "构装兽园",
    "SOUL_NEXUS_ELITE": "灵魂枢纽精英",
    "MECHA_KNIGHT_ELITE": "机甲骑士精英",
    "KNIGHTS_ELITE": "骑士团精英",
    "AEONGLASS_BOSS": "永世沙漏Boss",
    "TEST_SUBJECT_BOSS": "实验体Boss",
    "QUEEN_BOSS": "女王Boss",
    "RUBY_RAIDERS_NORMAL": "红宝石劫掠者",
    "THE_INSATIABLE_BOSS": "饕餮巨兽Boss",
}

EVENT_CN = {
    "NEOW": "涅奥",
    "TEZCATARA": "特斯卡塔拉",
    "VAKUU": "瓦库",
    "WOOD_CARVINGS": "木雕",
    "TEA_MASTER": "茶艺大师",
    "RELIC_TRADER": "遗物商人",
    "SLIPPERY_BRIDGE": "湿滑断桥",
    "DOLL_ROOM": "人偶屋",
    "RANWID_THE_ELDER": "长老兰维德",
    "GRAVE_OF_THE_FORGOTTEN": "遗忘者之墓",
    "BATTLEWORN_DUMMY": "战痕累累的训练假人",
}

CARD_CN = {
    "STRIKE_IRONCLAD": "打击",
    "DEFEND_IRONCLAD": "防御",
    "BASH": "痛击",
    "POMMEL_STRIKE": "剑柄打击",
    "SHRUG_IT_OFF": "耸肩无视",
    "HEADBUTT": "头槌",
    "BREAKTHROUGH": "突破",
    "THUNDERCLAP": "雷鸣拍击",
    "DISMANTLE": "拆解",
    "DARK_EMBRACE": "黑暗之拥",
    "FEEL_NO_PAIN": "无惧疼痛",
    "RUPTURE": "撕裂",
    "OFFERING": "祭品",
    "BRAND": "烙印",
    "TAUNT": "挑衅",
    "TWIN_STRIKE": "双重打击",
    "EVIL_EYE": "邪眼",
    "HOWL_FROM_BEYOND": "彼岸嚎叫",
    "BATTLE_TRANCE": "战斗专注",
    "DRUM_OF_BATTLE": "战鼓",
    "SECOND_WIND": "重振精神",
    "CRIMSON_MANTLE": "绯红披风",
    "ARMAMENTS": "武装",
    "BLOOD_WALL": "血墙",
    "DISCOVERY": "发现",
    "BLUDGEON": "重锤",
    "UPPERCUT": "上勾拳",
    "IMPERVIOUS": "岿然不动",
    "FIEND_FIRE": "恶魔之焰",
    "FEED": "狂宴",
    "WHIRLWIND": "旋风斩",
    "DEMON_FORM": "恶魔形态",
    "CORRUPTION": "腐化",
    "BARRICADE": "壁垒",
    "INFLAME": "燃烧",
    "BODY_SLAM": "全身撞击",
    "KI_REST": "韵律休止(跨职业)",
    "RIGHT_HAND_HAND": "右手之手(奥斯蒂·跨职业)",
}

POTION_CN = {
    "LIQUID_BRONZE": "荆棘药水(液态青铜)",
    "SNECKO_OIL": "异蛇之油",
    "FIRE_POTION": "火焰药水",
    "SKILL_POTION": "技能药水",
    "ATTACK_POTION": "攻击药水",
    "POWER_POTION": "能力药水",
    "DEXTERITY_POTION": "敏捷药水",
    "VULNERABLE_POTION": "易伤药水",
    "FLEX_POTION": "肌肉药水",
    "BLOCK_POTION": "格挡药水",
    "ENERGY_POTION": "能量药水",
    "CLARITY": "明晰提取物",
    "LIQUID_MEMORIES": "液态记忆",
    "FRUIT_JUICE": "果汁",
    "SHACKLING_POTION": "束缚药水",
    "BEETLE_JUICE": "甲虫汁",
    "POTION_OF_BINDING": "缚魂药水",
    "SWIFT_POTION": "迅捷药水",
    "FOUL_POTION": "污浊药水",
    "FORTIFIER": "坚固药水",
    "SPEED_POTION": "速度药水",
    "POTION_SHAPED_ROCK": "药水形状的石头",
}

RELIC_CN = {
    "MERCURY_HOURGLASS": "水银沙漏",
    "HAPPY_FLOWER": "开心小花",
    "GIRYA": "壶铃",
    "OLD_COIN": "古钱币",
    "AMETHYST_AUBERGINE": "紫晶茄子",
    "ROYAL_PILLOW": "皇家枕头",
    "PERMAFROST": "永冻石",
    "BRONZE_SCALES": "铜质鳞片",
    "KALEIDOSCOPE": "万花筒",
    "PEN_NIB": "钢笔尖",
    "ANCHOR": "船锚",
    "ORICHALCUM": "山铜",
    "PARRYING_SHIELD": "招架盾",
    "LETTER_OPENER": "开信刀",
    "VAJRA": "金刚杵",
}

ROOM_CN = {
    "Event": "事件",
    "Monster": "普通战",
    "Elite": "精英战",
    "Boss": "Boss战",
    "RestSite": "火堆",
    "Shop": "商店",
    "Treasure": "宝箱",
    "Unknown": "未知",
}

def cn_enc(enc):
    enc = enc.strip().rstrip(".")
    if "/" in enc:
        return enc
    return f"{ENCOUNTER_CN.get(enc, enc)}({enc})"

def cn_card(cid):
    cid = cid.strip()
    return f"{CARD_CN.get(cid, cid)}"

def cn_pot(pid):
    pid = pid.strip()
    return POTION_CN.get(pid, pid)

def cn_rel(rid):
    rid = rid.strip()
    return RELIC_CN.get(rid, rid)

def cn_event(eid):
    eid = eid.strip()
    return EVENT_CN.get(eid, eid)

def parse_seed_log(stdout_path):
    rows = []
    cur = None
    pending_encounter = ""
    last_combat_turns = []
    in_combat = False
    cur_combat_name = ""

    def flush():
        nonlocal cur
        if cur is not None:
            rows.append(cur)
            cur = None

    with open(stdout_path, encoding="utf-8", errors="replace") as f:
        for line in f:
            s = line.strip()
            m = re.search(r"Act (\d+) entered: act=(\S+), boss=(\S+)", s)
            if m:
                act_n = int(m.group(1))
                boss = m.group(3).rstrip(",")
                flush()
                rows.append({"header": f"Act {act_n} Boss: {cn_enc(boss)}"})
                continue

            m = re.search(r"Entering (\w+) room \(Act (\d+), Floor (\d+)\)", s)
            if m:
                flush()
                rm, act_n, fl = m.group(1), int(m.group(2)), int(m.group(3))
                in_combat = rm in ("Monster", "Elite", "Boss")
                cur = {
                    "act": act_n,
                    "floor": fl,
                    "room": ROOM_CN.get(rm, rm),
                    "encounter": pending_encounter if in_combat else "",
                    "hp": "—",
                    "actions": [],
                }
                if in_combat:
                    last_combat_turns = []
                    cur_combat_name = pending_encounter
                    pending_encounter = ""
                continue

            if "Creating NCombatRoom" in s:
                m2 = re.search(r"encounter=(\S+)", s)
                if m2:
                    enc = m2.group(1).rstrip(".")
                    pending_encounter = cn_enc(enc)
                    if cur is not None and cur["room"] in ("普通战", "精英战", "Boss战") and not cur["encounter"]:
                        cur["encounter"] = pending_encounter
                        cur_combat_name = pending_encounter
                        pending_encounter = ""
                continue

            if cur is None:
                continue

            m_play = re.search(r"\[Bench\] (T\d+ Play .+)$", s)
            if m_play and in_combat:
                msg = m_play.group(1)
                # Translate card/enemy IDs inline where simple
                last_combat_turns.append(msg)
                continue

            if "[Bench]" in s:
                msg = s[s.find("[Bench]") + len("[Bench] "):]
                if msg.startswith(("Waiting for", "Clicking ", "Selecting configured")):
                    continue
                if msg.startswith("Combat WON"):
                    m_hp = re.search(r"HP (\d+->\d+, -\d+)", msg)
                    if m_hp:
                        cur["hp"] = m_hp.group(1)
                    if "未用药水:" in msg:
                        cur["actions"].append(msg[msg.find("未用药水:"):])
                    continue
                if msg.startswith("Player DIED"):
                    cur["hp"] = "阵亡"
                    cur["actions"].append("阵亡: " + msg)
                    continue
                if msg.startswith("DraftOffers:"):
                    cur["actions"].append("抓牌 " + msg[len("DraftOffers: "):])
                    continue
                if msg.startswith("DraftSynergyRanker"):
                    cur["actions"].append("抓牌 " + msg)
                    continue
                if msg.startswith("EventOffers"):
                    cur["actions"].append("事件选项 " + msg[len("EventOffers "):])
                    continue
                if msg.startswith("EventAnalyzer chose"):
                    m_ev = re.search(r"EventAnalyzer chose ([^:]+): (.+)", msg)
                    if m_ev:
                        cur["actions"].append(f"选事件【{cn_event(m_ev.group(1))}】: {m_ev.group(2)}")
                    else:
                        cur["actions"].append(msg)
                    continue
                if msg.startswith("RestSiteAnalyzer selected"):
                    op = msg.split()[-1]
                    op_cn = {"SMITH": "敲牌", "HEAL": "休息回血", "DIG": "挖掘", "LIFT": "举铁"}.get(op, op)
                    cur["actions"].append(f"火堆: {op_cn}")
                    continue
                if msg.startswith("Upgrading top card:"):
                    up_msg = "升级: " + msg[len("Upgrading top card: "):]
                    if cur["room"] != "火堆":
                        for prev in reversed(rows):
                            if prev.get("room") == "火堆":
                                prev["actions"].append(up_msg)
                                up_msg = ""
                                break
                    if up_msg:
                        cur["actions"].append(up_msg)
                    continue
                if msg.startswith("ShopAnalyzer buying"):
                    cur["actions"].append("商店" + msg[len("ShopAnalyzer buying"):])
                    continue
                if msg.startswith("Using potion"):
                    m_p = re.search(r"Using potion (\S+) \((.+)\)", msg)
                    if m_p:
                        cur["actions"].append(f"交药【{cn_pot(m_p.group(1))}】({m_p.group(2)})")
                    else:
                        cur["actions"].append(msg)
                    continue
                if msg.startswith("Defeat confirmed"):
                    continue
                if msg.startswith("RouteAnalyzer"):
                    continue
                if msg.startswith("ShopAnalyzer finished"):
                    continue
                cur["actions"].append(msg)
                continue

            if "obtained RELIC." in s:
                m2 = re.search(r"obtained RELIC\.(\S+)", s)
                if m2:
                    cur["actions"].append(f"得遗物【{cn_rel(m2.group(1))}】")
            elif "obtained POTION." in s:
                m2 = re.search(r"obtained POTION\.(\S+)", s)
                if m2:
                    cur["actions"].append(f"得药水【{cn_pot(m2.group(1))}】")
            elif "obtained CARD." in s and "special" in s:
                m2 = re.search(r"obtained CARD\.(\S+)", s)
                if m2:
                    cur["actions"].append(f"特殊得牌【{cn_card(m2.group(1))}】")

    flush()
    return rows, cur_combat_name, last_combat_turns


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("run_dir", help="Path to benchmark run directory")
    ap.add_argument("--seed", default="", help="Optional specific seed to expand full floor-by-floor table")
    args = ap.parse_args()

    res_path = os.path.join(args.run_dir, "results.jsonl")
    if os.path.exists(res_path):
        print(f"## 基准测试汇总：`{os.path.basename(args.run_dir)}`\n")
        print("| 种子 | 结果 | 层数 | 胜场 | 总掉血 | 用药 | 牌库/遗物 | 死因遭遇 | 耗时 |")
        print("| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :--- | :---: |")
        with open(res_path, encoding="utf-8") as f:
            for line in f:
                if not line.strip():
                    continue
                d = json.loads(line)
                res_s = "**通关**" if d.get("victory") else "阵亡"
                killer = d.get("killer_encounter_title") or d.get("killer_encounter_id") or "—"
                if d.get("killer_encounter_id") and killer == d.get("killer_encounter_id"):
                    killer = cn_enc(killer)
                print(
                    f"| `{d['seed']}` | {res_s} | Act{d.get('act_reached')} F{d.get('floor_reached')} "
                    f"| {d.get('combats_won')}/{d.get('combats_entered')} | {d.get('total_hp_lost')} "
                    f"| {d.get('potions_used')} | {d.get('deck_size')}/{d.get('relics_count')} "
                    f"| {killer} | {d.get('duration_sec')}s |"
                )
        print()

    seeds = [args.seed] if args.seed else []
    if not seeds:
        for fn in sorted(os.listdir(args.run_dir)):
            if fn.endswith("_stdout.log"):
                m = re.match(r"seed_([^_]+)_", fn)
                if m:
                    seeds.append(m.group(1))

    for seed in seeds:
        matches = [
            os.path.join(args.run_dir, fn)
            for fn in sorted(os.listdir(args.run_dir))
            if f"seed_{seed}_" in fn and fn.endswith("_stdout.log")
        ]
        if not matches:
            continue
        rows, last_enc, last_turns = parse_seed_log(matches[0])
        print(f"## 种子 `{seed}` 逐层中文审计记录\n")
        print("| 层数 | 房间 / 遭遇 | 血量 | 关键决策（含抓牌全部选项与评分） |")
        print("| :--- | :--- | :---: | :--- |")
        for r in rows:
            if "header" in r:
                print(f"| — | **{r['header']}** | — | — |")
                continue
            rm_enc = r["room"] + (f" · {r['encounter']}" if r["encounter"] else "")
            acts = "；".join(r["actions"]) if r["actions"] else "—"
            acts = acts.replace("|", "\\|")
            print(f"| Act{r['act']} F{r['floor']:02d} | {rm_enc} | {r['hp']} | {acts} |")
        if last_turns and any(r.get("hp") == "阵亡" for r in rows if "hp" in r):
            print(f"\n### `{seed}` 最终战（{last_enc}）逐回合出牌")
            for t in last_turns:
                print(f"- {t}")
        print()


if __name__ == "__main__":
    main()
