#!/usr/bin/env python3
"""
Format a Sts2Trainer benchmark run directory into a readable Chinese Markdown audit report.
Includes full floor-by-floor trace, localized Chinese names, ALL draft card choices with scores,
unused potions on high HP loss, and final boss/death turn summary.
"""
import argparse
import collections
import json
import os
import re
import struct
import sys

DEFAULT_STS2_PCK = r"D:\Steam\steamapps\common\Slay the Spire 2\SlayTheSpire2.pck"
_ZHS_CACHE: dict[str, dict[str, str]] | None = None


def _clean_zhs_title(text: str) -> str:
    s = re.sub(r"\[/?[a-zA-Z0-9_=#-]+\]", "", text or "")
    s = re.sub(r"#C\{[^}]*\}", "", s)
    s = re.sub(r"\{[^}]*\}", "", s)
    return re.sub(r"\s+", " ", s).strip()


def _load_zhs_localization() -> dict[str, dict[str, str]]:
    global _ZHS_CACHE
    if _ZHS_CACHE is not None:
        return _ZHS_CACHE

    tables: dict[str, dict[str, str]] = {
        "cards": {},
        "relics": {},
        "potions": {},
        "monsters": {},
        "encounters": {},
        "powers": {},
        "afflictions": {},
        "characters": {},
        "events": {},
        "ancients": {},
    }
    pck_path = os.environ.get("STS2_PCK_PATH") or DEFAULT_STS2_PCK
    if not os.path.exists(pck_path):
        _ZHS_CACHE = tables
        return tables

    want_files = {f"{k}.json": k for k in tables}
    try:
        with open(pck_path, "rb") as f:
            if f.read(4) != b"GDPC":
                _ZHS_CACHE = tables
                return tables
            ver, _maj, _min, _pat = struct.unpack("<4I", f.read(16))
            file_base = 0
            if ver >= 2:
                _flags, file_base = struct.unpack("<IQ", f.read(12))
            if ver >= 3:
                dir_base = struct.unpack("<Q", f.read(8))[0]
                f.seek(dir_base)
            else:
                f.read(64)
            count = struct.unpack("<I", f.read(4))[0]
            located: list[tuple[str, int, int]] = []
            for _ in range(count):
                plen = struct.unpack("<I", f.read(4))[0]
                path = f.read(plen).rstrip(b"\x00").decode("utf-8", errors="replace")
                ofs, size = struct.unpack("<QQ", f.read(16))
                f.read(20 if ver >= 2 else 16)
                if path.startswith("localization/zhs/"):
                    fname = path.rsplit("/", 1)[-1]
                    if fname in want_files:
                        located.append((want_files[fname], ofs + file_base, size))
            for cat, offset, size in located:
                f.seek(offset)
                raw = json.loads(f.read(size).decode("utf-8"))
                suffix = ".name" if cat == "monsters" else ".title"
                dest = tables[cat]
                for k, v in raw.items():
                    if isinstance(v, str) and k.count(".") == 1 and k.endswith(suffix):
                        entry_id = k[: -len(suffix)].upper()
                        cleaned = _clean_zhs_title(v)
                        if cleaned:
                            dest[entry_id] = cleaned
    except Exception:
        pass

    _ZHS_CACHE = tables
    return tables


def tr_card(card_id: str) -> str:
    if not card_id:
        return "—"
    s = str(card_id).strip()
    plus = "+" if s.endswith("+") else ""
    base = s[:-1] if plus else s
    up = base.upper()
    if up == "CARD_REMOVAL":
        return "删牌服务"
    zhs = _load_zhs_localization()["cards"]
    if up in zhs:
        return zhs[up] + plus
    return cn_card(base) + plus


def tr_relic(relic_id: str) -> str:
    if not relic_id:
        return "—"
    up = str(relic_id).strip().upper()
    if up == "CARD_REMOVAL":
        return "删牌服务"
    zhs = _load_zhs_localization()["relics"]
    return zhs.get(up, str(relic_id))


def tr_potion(potion_id: str) -> str:
    if not potion_id:
        return "—"
    up = str(potion_id).strip().upper()
    zhs = _load_zhs_localization()["potions"]
    return zhs.get(up, str(potion_id))


def tr_monster(monster_id: str) -> str:
    if not monster_id:
        return "—"
    s = str(monster_id).strip()
    suffix = ""
    if "#" in s:
        base, idx_part = s.split("#", 1)
        suffix = f"#{idx_part}"
    else:
        base = s
    up = base.upper()
    locs = _load_zhs_localization()
    name = locs["monsters"].get(up) or locs["encounters"].get(up)
    return (name + suffix) if name else s


def tr_encounter(enc_id: str) -> str:
    if not enc_id:
        return "—"
    up = str(enc_id).strip().upper()
    locs = _load_zhs_localization()
    if up in locs["encounters"]:
        return locs["encounters"][up]
    return ENCOUNTER_CN.get(up, str(enc_id))


def tr_power(power_id: str) -> str:
    if not power_id:
        return "—"
    up = str(power_id).strip().upper()
    zhs = _load_zhs_localization()["powers"]
    if up in zhs:
        return zhs[up]
    if not up.endswith("_POWER") and f"{up}_POWER" in zhs:
        return zhs[f"{up}_POWER"]
    return str(power_id)


def tr_affliction(aff_id: str) -> str:
    if not aff_id:
        return ""
    up = str(aff_id).strip().upper()
    zhs = _load_zhs_localization()["afflictions"]
    return zhs.get(up, str(aff_id))


def tr_char(char_id: str) -> str:
    if not char_id:
        return "—"
    up = str(char_id).strip().upper()
    zhs = _load_zhs_localization()["characters"]
    return zhs.get(up, str(char_id))


def tr_room(room_type: str) -> str:
    return {
        "Monster": "普通",
        "Elite": "精英",
        "Boss": "Boss",
        "Event": "事件",
        "Shop": "商店",
        "RestSite": "火堆",
        "Treasure": "宝箱",
    }.get(str(room_type), str(room_type))


def tr_outcome(outcome: str, victory: bool) -> str:
    if victory:
        return "胜利"
    return {
        "defeat": "阵亡",
        "timeout": "超时",
        "error": "异常",
        "crash_or_no_result": "崩溃",
    }.get(str(outcome), str(outcome))


def tr_action(action: str) -> str:
    s = str(action or "").strip()
    if not s:
        return s
    if s.startswith("POTION:"):
        rest = s[len("POTION:"):]
        if "->" in rest:
            pid, tgt = rest.split("->", 1)
            return f"药水:{tr_potion(pid)}→{tr_monster(tgt)}"
        return f"药水:{tr_potion(rest)}"
    if "->" in s:
        cid, tgt = s.split("->", 1)
        return f"{tr_card(cid)}→{tr_monster(tgt)}"
    return tr_card(s)


def tr_shop_item_id(item_id: str, kind: str = "") -> str:
    up = str(item_id or "").strip().upper()
    if up == "CARD_REMOVAL":
        return "删牌服务"
    k = str(kind or "").lower()
    if k == "relic":
        return tr_relic(up)
    if k == "potion":
        return tr_potion(up)
    if k == "card":
        return tr_card(item_id)
    locs = _load_zhs_localization()
    return locs["relics"].get(up) or locs["potions"].get(up) or locs["cards"].get(up) or str(item_id)


def tr_intent(intent: str) -> str:
    return {
        "ExhaustHand": "消耗手牌",
        "DiscardHand": "弃置手牌",
        "FetchFromCombatPile": "牌堆检索",
        "UpgradeHand": "手牌升级",
        "UpgradeDeck": "牌库升级",
        "RemoveDeck": "牌库删牌",
        "TransformDeck": "牌库变化",
        "DuplicateDeck": "牌库复制",
        "EnchantDeck": "牌库附魔",
    }.get(str(intent), str(intent))


def tr_source(src: str) -> str:
    if not src:
        return "—"
    base_map = {
        "Discard": "弃牌堆",
        "Draw": "抽牌堆",
        "Hand": "手牌",
        "Exhaust": "消耗堆",
    }
    if src in base_map:
        return base_map[src]
    up = str(src).strip().upper()
    locs = _load_zhs_localization()
    return locs["cards"].get(up) or locs["potions"].get(up) or locs["relics"].get(up) or str(src)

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


def _md_cell(val) -> str:
    s = str(val if val is not None else "").replace("\r", " ").replace("\n", " ").replace("|", "\\|")
    return s


def _fmt_hand(hand_list: list[dict]) -> str:
    parts = []
    for c in hand_list or []:
        cid = tr_card(c.get("id", "?") + ("+" if c.get("up") else ""))
        cost = c.get("cost", "?")
        flags = []
        if not c.get("playable", True):
            flags.append("不可用")
        aff = c.get("aff") or ""
        if aff:
            flags.append(tr_affliction(aff))
        suffix = f"[{','.join(flags)}]" if flags else ""
        parts.append(f"{cid}({cost}){suffix}")
    return "、".join(parts) if parts else "—"


def _fmt_powers(powers: list[dict], flags: dict | None = None) -> str:
    parts = []
    for p in powers or []:
        pid = tr_power(p.get("id", "?"))
        amt = p.get("amt", 0)
        disp = p.get("disp", amt)
        if disp != amt:
            parts.append(f"{pid}({disp}/{amt})")
        else:
            parts.append(f"{pid}({amt})")
    if flags:
        if flags.get("facing", 0) != 0:
            parts.append(f"朝向={flags['facing']}")
        if flags.get("unmovable_rem", 0) > 0:
            parts.append(f"不动余={flags['unmovable_rem']}")
        if flags.get("paels_ready"):
            parts.append("佩尔军团就绪")
        if flags.get("no_block"):
            parts.append("禁格挡")
        if flags.get("no_draw"):
            parts.append("禁过牌")
    return "、".join(parts) if parts else "—"


def _fmt_enemies(enemies: list[dict]) -> str:
    parts = []
    for e in enemies or []:
        art = f" 人工制品={e.get('artifact')}" if e.get("artifact", 0) > 0 else ""
        blk = f" 甲={e.get('block')}" if e.get("block", 0) > 0 else ""
        name = tr_monster(f"{e.get('id', '?')}#{e.get('idx', '?')}")
        parts.append(f"{name}({e.get('hp')}/{e.get('max_hp')}{blk}{art}):{e.get('intent', '?')}")
    return "；".join(parts) if parts else "—"


def _load_audit_dataset(run_dirs: list[str]) -> tuple[list[dict], dict[str, list[dict]], list[str]]:
    results: list[dict] = []
    audits_by_key: dict[str, list[dict]] = {}
    audit_files: list[str] = []

    for rd in run_dirs:
        if not os.path.isdir(rd):
            continue
        res_path = os.path.join(rd, "results.jsonl")
        batch_name = os.path.basename(os.path.abspath(rd))
        if os.path.exists(res_path):
            with open(res_path, encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        rec = json.loads(line)
                    except json.JSONDecodeError:
                        continue
                    rec["_batch"] = batch_name
                    key = f"{batch_name}:{rec.get('seed')}:{rec.get('character')}:A{rec.get('ascension', 0)}"
                    rec["_key"] = key
                    results.append(rec)

        for fn in sorted(os.listdir(rd)):
            if not fn.endswith("_audit.jsonl"):
                continue
            path = os.path.join(rd, fn)
            audit_files.append(path)
            m = re.match(r"seed_(.+)_([A-Za-z0-9]+)_A(\d+)_audit\.jsonl$", fn)
            if m:
                key = f"{batch_name}:{m.group(1)}:{m.group(2).upper()}:A{int(m.group(3))}"
            else:
                key = f"{batch_name}:{fn}"
            events = []
            with open(path, encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        events.append(json.loads(line))
                    except json.JSONDecodeError:
                        continue
            audits_by_key[key] = events

    return results, audits_by_key, audit_files


def _match_audit_events(rec: dict, audits_by_key: dict[str, list[dict]]) -> list[dict]:
    key = rec.get("_key", "")
    if key in audits_by_key:
        return audits_by_key[key]
    seed = str(rec.get("seed", ""))
    batch = rec.get("_batch", "")
    for k, evs in audits_by_key.items():
        if k.startswith(f"{batch}:{seed}:"):
            return evs
    for k, evs in audits_by_key.items():
        if f":{seed}:" in k:
            return evs
    return []


def build_audit_report_md(run_dirs: list[str], results: list[dict], audits_by_key: dict[str, list[dict]]) -> str:
    lines: list[str] = []
    title_dirs = ", ".join(os.path.basename(os.path.abspath(d)) for d in run_dirs)
    lines.append(f"# Sts2Trainer 基准审计报告（`{title_dirs}`）")
    lines.append("")

    total = len(results)
    wins = sum(1 for r in results if r.get("victory"))
    defeats = sum(1 for r in results if not r.get("victory") and r.get("outcome") == "defeat")
    errors = total - wins - defeats
    act2_plus = sum(1 for r in results if r.get("act_reached", 0) >= 2)
    act3_plus = sum(1 for r in results if r.get("act_reached", 0) >= 3)
    boss1_plus = sum(1 for r in results if r.get("floor_reached", 0) >= 48)
    boss2_plus = sum(1 for r in results if len(r.get("act_bosses") or []) >= 4 or r.get("victory"))

    avg_hp_lost = (sum(r.get("total_hp_lost", 0) for r in results) / total) if total else 0.0
    avg_deck = (sum(r.get("deck_size", 0) for r in results) / total) if total else 0.0
    avg_pot = (sum(r.get("potions_used", 0) for r in results) / total) if total else 0.0
    avg_gold = (sum(r.get("gold", 0) for r in results) / total) if total else 0.0
    total_pred_err = sum(r.get("pred_error_turns", 0) for r in results)
    avg_pred_err = (total_pred_err / total) if total else 0.0

    # --- Table 1: Overview ---
    lines.append("## 1. 总览表")
    lines.append("")
    lines.append("| 指标 | 数值 |")
    lines.append("| :--- | :--- |")
    win_pct = (wins / total * 100.0) if total else 0.0
    lines.append(f"| 样本数 / 胜 / 负 / 异常 | {total} / {wins} ({win_pct:.1f}%) / {defeats} / {errors} |")
    lines.append(f"| Act2+ / Act3+ / 达F48+ / 双Boss通关或4Boss记录 | {act2_plus}/{total} · {act3_plus}/{total} · {boss1_plus}/{total} · {boss2_plus}/{total} |")
    lines.append(f"| 均战斗掉血 | {avg_hp_lost:.1f} |")
    lines.append(f"| 均牌库厚度 | {avg_deck:.1f} |")
    lines.append(f"| 均用药数 | {avg_pot:.1f} |")
    lines.append(f"| 均剩余金币 | {avg_gold:.1f} |")
    lines.append(f"| 总仿真误差回合 (`|err| >= 3`) | {total_pred_err}（均 {avg_pred_err:.2f}/局） |")
    lines.append("")

    lines.append("| 种子 | 角色 | 进阶 | 结果 | 进度 | 掉血 | 牌库 | 余金 | 用药 | 误差 | 遭遇Boss | 死因 |")
    lines.append("| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- | :--- |")
    for r in results:
        outcome = tr_outcome(str(r.get("outcome", "?")), bool(r.get("victory")))
        bosses = "、".join(tr_encounter(b) for b in (r.get("act_bosses") or [])) or "—"
        killer = r.get("killer_encounter_title") or (tr_encounter(r["killer_encounter_id"]) if r.get("killer_encounter_id") else "—")
        lines.append(
            f"| `{_md_cell(r.get('seed'))}` | {_md_cell(tr_char(r.get('character', '')))} | A{int(r.get('ascension', 0))} "
            f"| {outcome} | 第{r.get('act_reached', 0)}层/F{r.get('floor_reached', 0)} | {r.get('total_hp_lost', 0)} "
            f"| {r.get('deck_size', 0)} | {r.get('gold', 0)} | {r.get('potions_used', 0)} "
            f"| {r.get('pred_error_turns', 0)} | {_md_cell(bosses)} | {_md_cell(killer)} |"
        )
    lines.append("")

    # Pre-index events for tables 2-5
    pred_err_rows: list[dict] = []
    encounter_stats: dict[tuple[int, str, str], dict] = {}
    high_gold_runs: list[tuple[dict, list[str]]] = []
    missed_potions: collections.Counter[str] = collections.Counter()
    defeat_unused_pots: collections.Counter[str] = collections.Counter()
    heavy_fight_unused_pots: collections.Counter[str] = collections.Counter()
    empty_picks: collections.Counter[tuple[str, str]] = collections.Counter()
    zero_action_turns: list[dict] = []

    win_card_runs: collections.Counter[str] = collections.Counter()
    defeat_card_runs: collections.Counter[str] = collections.Counter()
    win_relic_runs: collections.Counter[str] = collections.Counter()
    defeat_relic_runs: collections.Counter[str] = collections.Counter()

    for r in results:
        seed = str(r.get("seed", "?"))
        evs = _match_audit_events(r, audits_by_key)

        deck_unique = set(r.get("final_deck") or [])
        relic_unique = set(r.get("relics") or [])
        if r.get("victory"):
            for c in deck_unique:
                win_card_runs[c] += 1
            for rel in relic_unique:
                win_relic_runs[rel] += 1
        else:
            for c in deck_unique:
                defeat_card_runs[c] += 1
            for rel in relic_unique:
                defeat_relic_runs[rel] += 1
            for p in r.get("unused_potions_at_end") or []:
                defeat_unused_pots[p] += 1

        # Index turn_start / turn_end by (encounter, turn) inside this run and track max sl_attempt per combat
        turn_start_map: dict[tuple[str, int], dict] = {}
        turn_end_map: dict[tuple[str, int], dict] = {}
        max_sl_attempt_by_combat: dict[tuple[int, int, str], int] = {}
        for ev in evs:
            if ev.get("kind") == "turn_resolve":
                d = ev.get("data") or {}
                if "sl_attempt" in d:
                    ckey = (int(ev.get("act", 0)), int(ev.get("floor", 0)), str(d.get("encounter", "")))
                    att = int(d.get("sl_attempt", 0))
                    if att > max_sl_attempt_by_combat.get(ckey, -1):
                        max_sl_attempt_by_combat[ckey] = att
        unbought_high_shop: list[str] = []

        for ev in evs:
            kind = ev.get("kind")
            act = int(ev.get("act", 0))
            floor = int(ev.get("floor", 0))
            data = ev.get("data") or {}

            if kind == "turn_start":
                key_t = (str(data.get("encounter", "")), int(data.get("turn", 0)))
                turn_start_map[key_t] = {"act": act, "floor": floor, "data": data}
            elif kind == "turn_end":
                key_t = (str(data.get("encounter", "")), int(data.get("turn", 0)))
                turn_end_map[key_t] = {"act": act, "floor": floor, "data": data}
                if len(data.get("actions_played") or []) == 0:
                    zero_action_turns.append({
                        "seed": seed,
                        "floor": floor,
                        "encounter": data.get("encounter", ""),
                        "turn": data.get("turn", 0),
                        "end_energy": data.get("end_energy", 0),
                    })
            elif kind == "turn_resolve":
                if data.get("revived"):
                    continue
                if "sl_attempt" in data:
                    ckey = (act, floor, str(data.get("encounter", "")))
                    if int(data.get("sl_attempt", 0)) < max_sl_attempt_by_combat.get(ckey, 0):
                        continue
                err = int(data.get("hp_err", 0))
                if data.get("counted_err"):
                    key_t = (str(data.get("encounter", "")), int(data.get("turn", 0)))
                    ts_entry = turn_start_map.get(key_t, {})
                    ts_data = ts_entry.get("data") or {}
                    pred_err_rows.append({
                        "seed": seed,
                        "floor": ts_entry.get("floor", floor),
                        "encounter": tr_encounter(data.get("encounter", "")),
                        "turn": data.get("turn", 0),
                        "pred": data.get("pred_hp_lost", 0),
                        "actual": data.get("actual_hp_lost", 0),
                        "err": err,
                        "counted": bool(data.get("counted_err", False)),
                        "actions": "、".join(tr_action(a) for a in (data.get("actions") or [])) or "—",
                        "hand": _fmt_hand(ts_data.get("hand") or []),
                        "powers": _fmt_powers(ts_data.get("player_powers") or [], ts_data.get("player_flags")),
                        "enemies": _fmt_enemies(ts_data.get("enemies") or []),
                    })
            elif kind == "combat_end":
                enc = str(data.get("encounter", "UNKNOWN"))
                rm = str(data.get("room_type", "UNKNOWN"))
                stat_key = (act, enc, rm)
                st = encounter_stats.setdefault(stat_key, {
                    "count": 0, "total_dmg": 0, "max_dmg": 0, "deaths": 0
                })
                hp_lost = int(data.get("hp_lost", 0))
                st["count"] += 1
                st["total_dmg"] += hp_lost
                if hp_lost > st["max_dmg"]:
                    st["max_dmg"] = hp_lost
                if data.get("result") == "defeat":
                    st["deaths"] += 1
                if hp_lost >= 15:
                    for p in data.get("unused_potions") or []:
                        heavy_fight_unused_pots[p] += 1
            elif kind == "potion_missed":
                missed_potions[str(data.get("id", "UNKNOWN"))] += 1
            elif kind == "card_select":
                if len(data.get("picked") or []) == 0:
                    empty_picks[(str(data.get("intent", "")), str(data.get("source", "")))] += 1
            elif kind == "shop":
                for it in data.get("items") or []:
                    if not it.get("bought") and int(it.get("score", 0)) >= 66:
                        aff_s = "可买" if it.get("affordable") else "买不起"
                        item_name = tr_shop_item_id(str(it.get("id", "")), str(it.get("kind", "")))
                        unbought_high_shop.append(f"{item_name}({it.get('cost')}金,分{it.get('score')},{aff_s})")

        if int(r.get("gold", 0)) > 250:
            high_gold_runs.append((r, unbought_high_shop))

    # --- Table 2: Simulation Error Top 15 ---
    lines.append("## 2. 仿真误差 Top 15 回合表")
    lines.append("")
    pred_err_rows.sort(key=lambda x: (1 if x["counted"] else 0, abs(x["err"])), reverse=True)
    top_errs = pred_err_rows[:15]
    if not top_errs:
        lines.append("无仿真误差回合（`|误差| >= 3` 为 0）。")
    else:
        lines.append("| 种子 | 层数 | 遭遇战 | 回合 | 预测掉血 | 实际掉血 | 误差 | 本回合出牌 | 手牌 | 玩家状态 | 敌人意图 |")
        lines.append("| :--- | :---: | :--- | :---: | :---: | :---: | :---: | :--- | :--- | :--- | :--- |")
        for row in top_errs:
            lines.append(
                f"| `{_md_cell(row['seed'])}` | F{row['floor']} | {_md_cell(row['encounter'])} | T{row['turn']} "
                f"| {row['pred']} | {row['actual']} | {row['err']:+d} | {_md_cell(row['actions'])} "
                f"| {_md_cell(row['hand'])} | {_md_cell(row['powers'])} | {_md_cell(row['enemies'])} |"
            )
    lines.append("")

    # --- Table 3: Defeat Autopsy Cards ---
    lines.append("## 3. 败局尸检卡")
    lines.append("")
    defeat_runs = [r for r in results if not r.get("victory")]
    if not defeat_runs:
        lines.append("本批无败局。")
        lines.append("")
    for r in defeat_runs:
        seed = str(r.get("seed", "?"))
        evs = _match_audit_events(r, audits_by_key)
        last_combat_end = None
        for ev in reversed(evs):
            if ev.get("kind") == "combat_end":
                last_combat_end = ev.get("data") or {}
                break
        killer = r.get("killer_encounter_title") or (tr_encounter(r["killer_encounter_id"]) if r.get("killer_encounter_id") else "—")
        killer_hp = r.get("killer_remaining_hp") or {}
        killer_hp_s = "、".join(f"{tr_monster(k)}:{v}" for k, v in killer_hp.items()) or "—"
        unused_pots = "、".join(tr_potion(p) for p in (r.get("unused_potions_at_end") or [])) or "—"
        relics = "、".join(tr_relic(rel) for rel in (r.get("relics") or [])) or "—"
        deck = "、".join(tr_card(c) for c in (r.get("final_deck") or [])) or "—"
        start_hp = last_combat_end.get("start_hp", "—") if last_combat_end else "—"
        turns_cnt = last_combat_end.get("turns", "—") if last_combat_end else "—"

        lines.append(f"### 败局 `{seed}`（第{r.get('act_reached', 0)}层 F{r.get('floor_reached', 0)} · {killer}）")
        lines.append("")
        lines.append("| 字段 | 详情 |")
        lines.append("| :--- | :--- |")
        lines.append(f"| 击杀者剩余血量 | `{_md_cell(killer_hp_s)}` |")
        lines.append(f"| 进场血量 / 回合数 | {start_hp} / {turns_cnt} |")
        lines.append(f"| 死时未用药水 | `{_md_cell(unused_pots)}` |")
        lines.append(f"| 遗物 ({len(r.get('relics') or [])}) | `{_md_cell(relics)}` |")
        lines.append(f"| 最终牌库 ({len(r.get('final_deck') or [])}) | `{_md_cell(deck)}` |")
        lines.append("")

        killer_id = str(r.get("killer_encounter_id") or (last_combat_end.get("encounter") if last_combat_end else ""))
        # Collect turns for the final encounter instance (from last turn_start backwards up to combat_end)
        final_enc_starts: list[dict] = []
        final_enc_ends: dict[int, dict] = {}
        final_enc_resolves: dict[int, dict] = {}
        for ev in reversed(evs):
            kind = ev.get("kind")
            data = ev.get("data") or {}
            if kind == "combat_end" and final_enc_starts:
                break
            if killer_id and str(data.get("encounter", "")) != killer_id:
                if final_enc_starts:
                    break
                continue
            if kind == "turn_start":
                final_enc_starts.append(data)
            elif kind == "turn_end":
                final_enc_ends[int(data.get("turn", 0))] = data
            elif kind == "turn_resolve":
                final_enc_resolves[int(data.get("turn", 0))] = data

        final_enc_starts.reverse()
        last_3 = final_enc_starts[-3:]
        if last_3:
            lines.append("**死前最后 3 回合：**")
            lines.append("")
            for ts in last_3:
                tnum = int(ts.get("turn", 0))
                te = final_enc_ends.get(tnum, {})
                tr = final_enc_resolves.get(tnum, {})
                acts = "、".join(tr_action(a) for a in (te.get("actions_played") or tr.get("actions") or [])) or "（无操作）"
                pred_s = tr.get("pred_hp_lost", te.get("pred_hp_lost", "?"))
                act_s = tr.get("actual_hp_lost", "?")
                err_s = tr.get("hp_err", "?")
                lines.append(
                    f"- **第{tnum}回合** | 血量 `{ts.get('hp')}/{ts.get('max_hp')}` 能量 `{ts.get('energy')}/{ts.get('max_energy')}` 格挡 `{ts.get('block')}` | "
                    f"状态：`{_fmt_powers(ts.get('player_powers') or [], ts.get('player_flags'))}`"
                )
                lines.append(f"  - 手牌：`{_fmt_hand(ts.get('hand') or [])}`")
                lines.append(f"  - 敌人：`{_fmt_enemies(ts.get('enemies') or [])}`")
                lines.append(f"  - 出牌：`{acts}` | 预测掉血={pred_s} 实际掉血={act_s} 误差={err_s}")
                pevals = tr.get("potions_eval") or []
                if pevals:
                    pe_s = "；".join(
                        f"{tr_potion(pe.get('id', ''))}(估值={pe.get('ev')},阈值={pe.get('th')},{'已用' if pe.get('used') else '未用'},{pe.get('reason')})"
                        for pe in pevals
                    )
                    lines.append(f"  - 药水评估：`{pe_s}`")
            lines.append("")

    # --- Table 4: Encounter HP-Loss Top 12 (by Act) ---
    lines.append("## 4. 遭遇战战损 Top 12（分层）")
    lines.append("")
    enc_list = sorted(encounter_stats.items(), key=lambda kv: kv[1]["total_dmg"], reverse=True)[:12]
    if not enc_list:
        lines.append("无遭遇战记录。")
    else:
        lines.append("| 层 | 遭遇战 | 房型 | 场次 | 总掉血 | 均掉血 | 最大掉血 | 阵亡 |")
        lines.append("| :---: | :--- | :---: | :---: | :---: | :---: | :---: | :---: |")
        for (act, enc, rm), st in enc_list:
            avg_d = st["total_dmg"] / st["count"] if st["count"] else 0.0
            lines.append(
                f"| 第{act}层 | {_md_cell(tr_encounter(enc))} | {tr_room(rm)} | {st['count']} | {st['total_dmg']} | {avg_d:.1f} | {st['max_dmg']} | {st['deaths']} |"
            )
    lines.append("")

    # --- Table 5: Resource Waste & Anomalies ---
    lines.append("## 5. 资源浪费与异常审计")
    lines.append("")
    lines.append("### 5.1 未花金币 > 250 的局")
    if not high_gold_runs:
        lines.append("- 无。")
    else:
        lines.append("| 种子 | 余金 | 进度 | 结果 | 商店错过的高分货 |")
        lines.append("| :--- | :---: | :---: | :---: | :--- |")
        for r, missed_shop in high_gold_runs:
            ms_s = "、".join(missed_shop[:6]) if missed_shop else "—"
            lines.append(
                f"| `{_md_cell(r.get('seed'))}` | {r.get('gold', 0)} | 第{r.get('act_reached', 0)}层/F{r.get('floor_reached', 0)} "
                f"| {tr_outcome(str(r.get('outcome', '')), bool(r.get('victory')))} | {_md_cell(ms_s)} |"
            )
    lines.append("")

    lines.append("### 5.2 满栏错过的药水")
    if not missed_potions:
        lines.append("- 无。")
    else:
        lines.append(f"- 总计 **{sum(missed_potions.values())}** 次：" + "，".join(f"`{tr_potion(k)}`×{v}" for k, v in missed_potions.most_common()))
    lines.append("")

    lines.append("### 5.3 囤到死 / 战后高频未用药水（单场掉血 >= 15）")
    lines.append("- 囤到死：" + ("，".join(f"`{tr_potion(k)}`×{v}" for k, v in defeat_unused_pots.most_common(10)) if defeat_unused_pots else "无。"))
    lines.append("- 重伤战后未用：" + ("，".join(f"`{tr_potion(k)}`×{v}" for k, v in heavy_fight_unused_pots.most_common(10)) if heavy_fight_unused_pots else "无。"))
    lines.append("")

    lines.append("### 5.4 空选（`picked=[]`）次数与来源")
    if not empty_picks:
        lines.append("- 无。")
    else:
        lines.append("| 选牌类型 | 来源 | 次数 |")
        lines.append("| :--- | :--- | :---: |")
        for (it, src), cnt in empty_picks.most_common():
            lines.append(f"| `{_md_cell(tr_intent(it))}` | `{_md_cell(tr_source(src))}` | {cnt} |")
    lines.append("")

    lines.append("### 5.5 0 操作回合")
    lines.append(f"- 总计 **{len(zero_action_turns)}** 回合。")
    if zero_action_turns:
        for z in zero_action_turns[:10]:
            lines.append(f"  - `{z['seed']}` F{z['floor']} `{tr_encounter(z['encounter'])}` 第{z['turn']}回合（剩余能量={z['end_energy']}）")
    lines.append("")

    lines.append("### 5.6 败局富集单卡 / 遗物 Top 10")
    lines.append("")
    def _enrichment_rows(win_map: collections.Counter[str], def_map: collections.Counter[str]) -> list[tuple[str, int, int, float]]:
        keys = set(def_map.keys())
        rows = []
        for k in keys:
            dc = def_map[k]
            wc = win_map[k]
            d_rate = dc / defeats if defeats else 0.0
            w_rate = wc / wins if wins else 0.0
            rows.append((k, dc, wc, d_rate - w_rate))
        rows.sort(key=lambda x: (x[3], x[1]), reverse=True)
        return rows[:10]

    lines.append("| 类型 | 名称 | 败局出现 | 胜局出现 | 富集差（败率-胜率） |")
    lines.append("| :---: | :--- | :---: | :---: | :---: |")
    card_enr = _enrichment_rows(win_card_runs, defeat_card_runs) if defeats else []
    relic_enr = _enrichment_rows(win_relic_runs, defeat_relic_runs) if defeats else []
    if not card_enr and not relic_enr:
        lines.append("| — | 无败局数据 | — | — | — |")
    else:
        for k, dc, wc, diff in card_enr:
            lines.append(f"| 卡牌 | `{_md_cell(tr_card(k))}` | {dc}/{defeats} | {wc}/{wins} | {diff:+.2f} |")
        for k, dc, wc, diff in relic_enr:
            lines.append(f"| 遗物 | `{_md_cell(tr_relic(k))}` | {dc}/{defeats} | {wc}/{wins} | {diff:+.2f} |")
    lines.append("")

    return "\n".join(lines)


def main():
    ap = argparse.ArgumentParser(description="Format Sts2Trainer benchmark run director(ies) into audit_report.md")
    ap.add_argument("run_dirs", nargs="+", help="One or more benchmark run directories")
    ap.add_argument("--out", default="", help="Optional output markdown path (defaults to <first_dir>/audit_report.md)")
    ap.add_argument("--seed", default="", help="Legacy fallback: optional specific seed for stdout.log table")
    args = ap.parse_args()

    results, audits_by_key, audit_files = _load_audit_dataset(args.run_dirs)
    if audit_files:
        md = build_audit_report_md(args.run_dirs, results, audits_by_key)
        out_path = args.out or os.path.join(args.run_dirs[0], "audit_report.md")
        os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
        with open(out_path, "w", encoding="utf-8", newline="\n") as f:
            f.write(md)
        print(out_path)
        return

    # Legacy fallback for older directories that only contain *_stdout.log
    run_dir = args.run_dirs[0]
    res_path = os.path.join(run_dir, "results.jsonl")
    if os.path.exists(res_path):
        print(f"## 基准测试汇总：`{os.path.basename(run_dir)}`\n")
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
        for fn in sorted(os.listdir(run_dir)):
            if fn.endswith("_stdout.log"):
                m = re.match(r"seed_([^_]+)_", fn)
                if m:
                    seeds.append(m.group(1))

    for seed in seeds:
        matches = [
            os.path.join(run_dir, fn)
            for fn in sorted(os.listdir(run_dir))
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
