#!/usr/bin/env python3
"""
Step-Level Zero-Leak Overworld Value Model Trainer V_theta(s_t) (Pure NumPy + stdlib).

Replays all valid completed runs chronologically from benchmark_runs/*_{char}_a{asc}
(results.jsonl or reconstructed from seed_*.log + *_audit.jsonl), emits step-level
(run_uid, s_t, y_win, sample_weight) tuples at draft/shop/choose_relic/event nodes
with ZERO post-hoc future leakage (no f48_hp, no end_gold), evaluates via strict
5-fold Stratified GroupKFold by run_uid, and exports a C#-ready JSON artifact
with shared synergy_sets, per-feature run counts, linear weights, and 5-fold MLP.
"""

from __future__ import annotations

import argparse
import collections
import datetime
import json
import math
import pathlib
import time
from typing import Any

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parent.parent
BENCH_ROOT = ROOT / "benchmark_runs"
OUT_DIR = ROOT / "ml_models"

IRONCLAD_STARTER = [
    "STRIKE_IRONCLAD", "STRIKE_IRONCLAD", "STRIKE_IRONCLAD", "STRIKE_IRONCLAD", "STRIKE_IRONCLAD",
    "DEFEND_IRONCLAD", "DEFEND_IRONCLAD", "DEFEND_IRONCLAD", "DEFEND_IRONCLAD",
    "BASH", "ASCENDERS_BANE",
]

SILENT_STARTER = [
    "STRIKE_SILENT", "STRIKE_SILENT", "STRIKE_SILENT", "STRIKE_SILENT", "STRIKE_SILENT",
    "DEFEND_SILENT", "DEFEND_SILENT", "DEFEND_SILENT", "DEFEND_SILENT", "DEFEND_SILENT",
    "NEUTRALIZE", "SURVIVOR", "ASCENDERS_BANE",
]

COMMON_CURSE_IDS = {
    "ASCENDERS_BANE", "DECAY", "DOUBT", "REGRET", "PAIN", "NORMALITY",
    "ENTHRALLED", "CLUMSY", "DEBT", "FOLLY", "SHAME", "WRITHE", "PARASITE",
    "INJURY", "SOOT",
}

COMMON_HEAL_RELICS = {
    "BURNING_BLOOD", "BLACK_BLOOD", "MEAT_ON_THE_BONE", "BLOOD_VIAL",
    "ETERNAL_FEATHER", "ROYAL_PILLOW", "REGAL_PILLOW", "PANTAGRAPH",
    "MEAL_TICKET", "TOY_ORNITHOPTER", "PAELS_BLOOD", "STRAWBERRY",
    "PEAR", "MANGO", "WAFFLE", "LEES_WAFFLE", "LOOMING_FRUIT",
}

COMMON_REMOVAL_CURSES = (
    "DECAY", "DEBT", "DOUBT", "REGRET", "PAIN", "NORMALITY", "FOLLY", "CLUMSY", "PARASITE",
)

ACT3_BOSSES = {"QUEEN_BOSS", "TEST_SUBJECT_BOSS", "AEONGLASS_BOSS"}

# Shared static ID sets exported verbatim into JSON so C# and Python compute bit-identical synergy features.
IRONCLAD_SYNERGY_SETS: dict[str, list[str]] = {
    "curse_ids": sorted(COMMON_CURSE_IDS),
    "exhaust_enablers": sorted({
        "BURNING_PACT", "TRUE_GRIT", "SECOND_WIND", "FIEND_FIRE", "STOKE",
        "OFFERING", "CORRUPTION", "HAVOC", "BRAND", "ASHWATER", "EXHUME",
        "SEEING_RED", "IMPERVIOUS", "INTIMIDATE", "SHOCKWAVE", "DISARM",
        "FEED", "INFERNAL_BLADE", "WARCRY", "SENTINEL",
    }),
    "self_hp_cards": sorted({
        "BLOODLETTING", "HEMOKINESIS", "OFFERING", "BRAND", "COMBUST",
        "BRUTALITY", "CRIMSON_MANTLE", "PAIN",
    }),
    "multihit_cards": sorted({
        "SWORD_BOOMERANG", "TWIN_STRIKE", "PUMMEL", "WHIRLWIND", "FIGHT_ME",
        "FIEND_FIRE", "DISMANTLE", "SPITE", "THRASH", "CONFLAGRATION",
        "MAD_SCIENCE", "EXTERMINATE", "ANNIHILATE",
    }),
    "str_sources": sorted({
        "INFLAME", "DEMON_FORM", "SPOT_WEAKNESS", "RUPTURE", "FIGHT_ME",
        "FLEX", "LIMIT_BREAK", "MIGHTY_WINGS", "VAJRA", "SHURIKEN",
        "GIRYA", "DU_VU_DOLL", "MUTAGENIC_STRENGTH", "RED_SKULL",
    }),
    "heal_relics": sorted(COMMON_HEAL_RELICS),
    "high_cost_cards": sorted({
        "BLUDGEON", "DEMON_FORM", "BARRICADE", "CORRUPTION", "FIEND_FIRE",
        "UPPERCUT", "IMPERVIOUS", "FLAME_BARRIER", "FIGHT_ME", "HOWL_FROM_BEYOND",
        "CARNAGE", "WHIRLWIND", "SHOCKWAVE", "CRIMSON_MANTLE", "UNMOVABLE",
        "JUGGERNAUT", "PYRE", "STONE_ARMOR", "STOMP", "BLOOD_WALL",
    }),
    "vuln_cards": sorted({
        "BASH", "UPPERCUT", "THUNDERCLAP", "SHOCKWAVE", "TREMBLE",
        "TAUNT", "MOLTEN_FIST", "CRUELTY", "TERROR",
    }),
    "real_attacks": sorted({
        "BASH", "POMMEL_STRIKE", "SWORD_BOOMERANG", "THUNDERCLAP", "UPPERCUT",
        "BLUDGEON", "FIEND_FIRE", "WHIRLWIND", "HEMOKINESIS", "IRON_WAVE",
        "HEADBUTT", "BREAKTHROUGH", "DISMANTLE", "FIGHT_ME", "THRASH",
        "TWIN_STRIKE", "PUMMEL", "CARNAGE", "ANGER", "RAMPAGE",
        "BODY_SLAM", "FEED", "STOMP", "MIGHTY_WEAPON", "BULLY",
        "SPITE", "CONFLAGRATION", "ASHEN_STRIKE", "PERF_STRIKE",
        "SETUP_STRIKE", "EXTERMINATE", "DROPKICK", "DROP_KICK", "CLASH",
        "RECKLESS_CHARGE", "MOLTEN_FIST", "CINDER", "GRAPPLE", "UNRELENTING",
        "GIANT_ROCK",
    }),
}

SILENT_SYNERGY_SETS: dict[str, list[str]] = {
    "curse_ids": sorted(COMMON_CURSE_IDS),
    "heal_relics": sorted(COMMON_HEAL_RELICS | {"PANTOGRAPH"}),
    "shiv_generators": sorted({
        "BLADE_DANCE", "CLOAK_AND_DAGGER", "INFINITE_BLADES", "STORM_OF_STEEL",
        "HIDDEN_DAGGERS", "LEADING_STRIKE", "FAN_OF_KNIVES", "KNIFE_TRAP",
        "BLADE_OF_INK", "UP_MY_SLEEVE", "NINJA_SCROLL",
    }),
    "shiv_scalers": sorted({
        "ACCURACY", "PHANTOM_BLADES", "ENVENOM", "AFTERIMAGE", "FINISHER",
        "SERPENT_FORM", "STRANGLE", "FAN_OF_KNIVES", "SHURIKEN", "KUNAI",
        "ORNAMENTAL_FAN", "HELICAL_DART", "NUNCHAKU",
    }),
    "poison_sources": sorted({
        "NOXIOUS_FUMES", "DEADLY_POISON", "BOUNCING_FLASK", "POISONED_STAB",
        "ENVENOM", "CORROSIVE_WAVE", "HAZE", "SNAKEBITE", "OUTBREAK",
        "BUBBLE_BUBBLE", "TWISTED_FUNNEL",
    }),
    "poison_amplifiers": sorted({
        "ACCELERANT", "BUBBLE_BUBBLE", "OUTBREAK", "MIRAGE", "BURST",
        "NIGHTMARE", "SNECKO_SKULL",
    }),
    "discard_enablers": sorted({
        "ACROBATICS", "PREPARED", "CALCULATED_GAMBLE", "SURVIVOR",
        "DAGGER_THROW", "SHADOW_STEP", "HIDDEN_DAGGERS", "STORM_OF_STEEL",
        "TOOLS_OF_THE_TRADE", "GAMBLING_CHIP",
    }),
    "discard_payoffs": sorted({
        "TACTICIAN", "REFLEX", "UNTOUCHABLE", "FLICK_FLACK", "MEMENTO_MORI",
        "RICOCHET", "ABRASIVE", "HAND_TRICK", "MASTER_PLANNER",
        "TOUGH_BANDAGES", "TINGSHA",
    }),
    "weak_vuln_sources": sorted({
        "NEUTRALIZE", "LEG_SWEEP", "SUCKER_PUNCH", "MALAISE", "EXPOSE",
        "TRACKING", "ASSASSINATE", "HAZE", "BLADE_OF_INK", "SUPPRESS",
        "PAPER_KRANE", "PAPER_PHROG", "BAG_OF_MARBLES", "RED_MASK",
    }),
    "payoff_attacks": sorted({
        "PREDATOR", "DASH", "FINISHER", "FLECHETTES", "PINPOINT", "POUNCE",
        "SKEWER", "BACKSTAB", "ECHOING_SLASH", "GRAND_FINALE", "MURDER",
        "PRECISE_CUT", "THE_HUNT", "STRANGLE", "DAGGER_SPRAY", "MEMENTO_MORI",
        "ASSASSINATE",
    }),
    "draw_and_highcost_cards": sorted({
        "ACROBATICS", "BACKFLIP", "EXPERTISE", "CALCULATED_GAMBLE", "PREDATOR",
        "ADRENALINE", "TOOLS_OF_THE_TRADE", "WELL_LAID_PLANS", "WRAITH_FORM",
        "SERPENT_FORM", "NIGHTMARE", "BULLET_TIME", "OUTBREAK", "LEG_SWEEP",
        "BOUNCING_FLASK", "DASH", "FAN_OF_KNIVES", "HAZE", "MALAISE", "SKEWER",
        "ENVENOM", "SNAKEBITE", "KNIFE_TRAP", "POUNCE", "PINPOINT", "MURDER",
        "SPEEDSTER", "UP_MY_SLEEVE",
    }),
    "dex_sources": sorted({
        "FOOTWORK", "ABRASIVE", "ANTICIPATE", "AFTERIMAGE", "SHADOWMELD",
        "WRAITH_FORM", "HELICAL_DART", "KUNAI", "ODDLY_SMOOTH_STONE",
        "ORNAMENTAL_FAN",
    }),
    "block_skills": sorted({
        "DEFLECT", "BACKFLIP", "LEG_SWEEP", "BLUR", "DODGE_AND_ROLL",
        "CLOAK_AND_DAGGER", "SURVIVOR", "ESCAPE_PLAN", "HAND_TRICK", "MIRAGE",
        "PIERCING_WAIL", "UNTOUCHABLE", "SHADOWMELD", "DASH", "DEFEND_SILENT",
    }),
}

# Preserve module-level aliases for any external importers targeting Ironclad v1
SYNERGY_SETS = IRONCLAD_SYNERGY_SETS
SYNERGY_SETS_FS = {k: frozenset(v) for k, v in SYNERGY_SETS.items()}

MACRO_NAMES = [
    "macro:act_norm",
    "macro:floor_norm",
    "macro:hp_ratio",
    "macro:max_hp_norm",
    "macro:gold_norm",
    "macro:deck_size",
    "macro:upgraded_count",
    "macro:upgrade_ratio",
    "macro:basic_strikes",
    "macro:basic_defends",
    "macro:curses",
    "macro:relic_count",
    "macro:max_energy",
]

IRONCLAD_SYNERGY_NAMES = [
    "syn:exhaust_fnp",
    "syn:exhaust_de",
    "syn:selfhp_rupture",
    "syn:multihit_str",
    "syn:highhp_healrelic",
    "syn:late_thin",
    "syn:energy_highcost",
    "syn:vuln_attacks",
]

SILENT_SYNERGY_NAMES = [
    "syn:shiv_scaler",
    "syn:poison_amp",
    "syn:discard_sly",
    "syn:weak_vuln_payoff",
    "syn:highhp_healrelic",
    "syn:late_thin",
    "syn:energy_draw_engine",
    "syn:dex_defense",
]

SYNERGY_NAMES = IRONCLAD_SYNERGY_NAMES

CHARACTER_CONFIGS: dict[str, dict[str, Any]] = {
    "IRONCLAD": {
        "starter_deck": IRONCLAD_STARTER,
        "starter_relics": {"BURNING_BLOOD"},
        "base_max_hp": 80,
        "removal_fallback": COMMON_REMOVAL_CURSES + ("STRIKE_IRONCLAD", "DEFEND_IRONCLAD"),
        "synergy_schema": "ironclad_v1",
        "synergy_names": IRONCLAD_SYNERGY_NAMES,
        "synergy_sets": IRONCLAD_SYNERGY_SETS,
    },
    "SILENT": {
        "starter_deck": SILENT_STARTER,
        "starter_relics": {"RING_OF_THE_SNAKE"},
        "base_max_hp": 70,
        "removal_fallback": COMMON_REMOVAL_CURSES + ("STRIKE_SILENT", "DEFEND_SILENT"),
        "synergy_schema": "silent_v1",
        "synergy_names": SILENT_SYNERGY_NAMES,
        "synergy_sets": SILENT_SYNERGY_SETS,
    },
}

CURATED_CN: dict[str, str] = {
    "STRIKE_IRONCLAD": "打击", "DEFEND_IRONCLAD": "防御", "BASH": "痛击", "ASCENDERS_BANE": "进阶之灾",
    "BURNING_PACT": "燃烧契约", "FEEL_NO_PAIN": "无惧疼痛", "DARK_EMBRACE": "黑暗之拥",
    "OFFERING": "祭品", "STOKE": "添柴", "BRAND": "烙印", "VICIOUS": "凶恶",
    "PILLAGE": "劫掠", "HOWL_FROM_BEYOND": "彼岸咆哮", "THRASH": "痛殴",
    "CRIMSON_MANTLE": "绯红披风", "FIGHT_ME": "与我一战", "RUPTURE": "撕裂",
    "SHRUG_IT_OFF": "耸肩无视", "TRUE_GRIT": "坚毅", "SECOND_WIND": "重振精神",
    "POMMEL_STRIKE": "剑柄打击", "SWORD_BOOMERANG": "飞剑回旋镖", "THUNDERCLAP": "闪电霹雳",
    "UPPERCUT": "上勾拳", "BATTLE_TRANCE": "战斗专注", "IMPERVIOUS": "岿然不动",
    "BLUDGEON": "重锤", "FIEND_FIRE": "恶魔之焰", "DEMON_FORM": "恶魔形态",
    "CORRUPTION": "腐化", "BARRICADE": "壁垒", "INFLAME": "燃烧", "PYRE": "薪火之源",
    "HEADBUTT": "头槌", "TREMBLE": "战栗", "BREAKTHROUGH": "突破", "EXTERMINATE": "杀灭",
    "FLAME_BARRIER": "火焰屏障", "WHIRLWIND": "旋风斩", "BLOODLETTING": "放血",
    "HEMOKINESIS": "御血术", "IRON_WAVE": "铁斩波", "ARMAMENTS": "武装",
    "TAUNT": "挑衅", "DISMANTLE": "拆卸", "MAD_SCIENCE": "疯狂科学",
    "BODY_SLAM": "全身撞击", "HAVOC": "破灭", "ENTHRALLED": "执迷", "DECAY": "腐朽",
    "STOMP": "践踏", "MIGHTY_WEAPON": "强悍武器", "STONE_ARMOR": "岩石铠甲",
    "BULLY": "欺凌", "BLOOD_WALL": "血墙", "UNMOVABLE": "屹立不倒", "JUGGERNAUT": "势不可挡",
    "FEED": "喂食", "APOTHEOSIS": "神话", "PRIMAL_FORCE": "原始力量", "GIANT_ROCK": "巨石",
    "INFERNAL_BLADE": "炼狱之刃", "SPITE": "怨恨", "CONFLAGRATION": "焚烧",
    "CRUELTY": "残忍", "ONE_TWO_PUNCH": "连环拳", "TWIN_STRIKE": "双重打击",
    "RAMPAGE": "暴走", "ANGER": "愤怒", "PERF_STRIKE": "完美打击", "SETUP_STRIKE": "探寻打击",
    "BLOOD_SOAKED_ROSE": "血染玫瑰", "SEAL_OF_GOLD": "黄金印", "PAELS_FLESH": "佩尔之肉",
    "PAELS_BLOOD": "佩尔之血", "PAELS_TOOTH": "佩尔之牙", "PAELS_CLAW": "佩尔之爪",
    "BREAD": "面包", "MEAL_TICKET": "餐券", "YUMMY_COOKIE": "美味曲奇",
    "PANTOGRAPH": "缩放仪", "VENERABLE_TEA_SET": "古老茶具", "ETERNAL_FEATHER": "永恒羽毛",
    "MOLTEN_EGG": "熔火之蛋", "PRAYER_WHEEL": "祈祷轮", "CAPTAINS_WHEEL": "船长之轮",
    "UNCEASING_TOP": "不休陀螺", "RAZOR_TOOTH": "剃刀牙", "GAME_PIECE": "棋子",
    "IRON_CLUB": "铁棒", "CLOAK_CLASP": "斗篷扣", "STURDY_CLAMP": "坚固钳",
    "DIAMOND_DIADEM": "钻石冠冕", "POCKETWATCH": "怀表", "MANGO": "芒果",
    "PEAR": "梨子", "STRAWBERRY": "草莓", "MEAT_ON_THE_BONE": "带骨肉",
    "ORICHALCUM": "奥利哈钢", "ANCHOR": "锚", "HORN_CLEAT": "船夹板",
    "PEN_NIB": "钢笔尖", "KUNAI": "苦无", "SHURIKEN": "手里剑",
    "ORNAMENTAL_FAN": "精致折扇", "GAMBLING_CHIP": "赌博筹码", "BAG_OF_MARBLES": "弹珠袋",
    "BAG_OF_PREPARATION": "准备背包", "LANTERN": "灯笼", "HAPPY_FLOWER": "开心花",
    "NUNCHAKU": "双截棍", "TUNING_FORK": "音叉", "THE_ABACUS": "算盘",
    "VAJRA": "金刚杵", "ODDLY_SMOOTH_STONE": "意外光滑的石头", "GORGET": "护喉甲",
    "BLESSED_ANTLER": "赐福鹿角", "SPIKED_GAUNTLETS": "尖刺护手", "PUMPKIN_CANDLE": "南瓜蜡烛",
    "LASTING_CANDY": "持久糖果", "JUZU_BRACELET": "佛珠手链", "REGAL_PILLOW": "皇家枕头",
    "BOWLER_HAT": "圆顶礼帽", "SHOVEL": "铲子", "WHETSTONE": "磨刀石",
    "WAR_PAINT": "战纹涂料", "CANDELABRUM": "烛台", "STONE_CRACKER": "破石器",
    "SELF_FORMING_CLAY": "自成型黏土", "FOSSILIZED_HELIX": "化石螺壳",
    "PETRIFIED_TOAD": "石化蟾蜍", "CHARONS_ASHES": "卡戎之灰", "DEAD_BRANCH": "枯树枝",
    "PAPER_PHROG": "纸蛙", "RED_MASK": "红面具", "MARK_OF_PAIN": "痛苦印记",
    "VELVET_CHOKER": "天鹅绒项圈", "PHILOSOPHERS_STONE": "贤者之石", "SOZU": "添水",
    "ECTOPLASM": "灵质", "RUNIC_PYRAMID": "符文金字塔", "SNECKO_EYE": "异蛇之眼",
    "COFFEE_DRIPPER": "咖啡滴壶", "FUSION_HAMMER": "聚变锤", "ASTROLABE": "星盘",
    "MIGHTY_WINGS": "强悍之翼", "FORGOTTEN_SOUL": "遗忘之魂",
    "QUEEN_BOSS": "女王", "TEST_SUBJECT_BOSS": "实验体", "AEONGLASS_BOSS": "永世沙漏",
    "EVOLVE": "进化", "METALLICIZE": "金属化", "COMBUST": "自燃",
    "BRUTALITY": "残暴", "FIRE_BREATHING": "火焰吐息", "CARNAGE": "残杀",
    "PUMMEL": "乱打", "SHOCKWAVE": "震荡波", "INTIMIDATE": "威慑", "DISARM": "缴械",
    "FORGOTTEN_RITUAL": "遗忘仪式", "CINDER": "余烬", "EXPECT_A_FIGHT": "期待战斗",
    "GRAPPLE": "擒拿", "DOMINATE": "主宰", "UNRELENTING": "不屈", "TREMOR": "震颤",
    "BELLOWS": "风箱", "LETTER_OPENER": "开信刀", "MERCURY_HOURGLASS": "水银沙漏",
    "CENTENNIAL_PUZZLE": "百年积木", "ART_OF_WAR": "战争艺术", "BURNING_BLOOD": "燃烧之血",
    # Silent (静默猎手) cards & relics (verified against sts2.dll & 20261229_210335_silent_a10 logs)
    "STRIKE_SILENT": "打击", "DEFEND_SILENT": "防御",
    "RING_OF_THE_SNAKE": "蛇之戒指", "TOUGH_BANDAGES": "结实绷带", "TINGSHA": "铜钹",
    "SNECKO_SKULL": "异蛇头骨", "TWISTED_FUNNEL": "扭曲漏斗", "HELICAL_DART": "螺旋飞镖",
    "NINJA_SCROLL": "忍者卷轴", "PAPER_KRANE": "纸鹤",
    "ABRASIVE": "磨蚀", "ACCELERANT": "触媒", "ACCURACY": "精准", "ACROBATICS": "杂技",
    "ADRENALINE": "肾上腺素", "AFTERIMAGE": "余像", "ANTICIPATE": "预判", "ASSASSINATE": "刺杀",
    "BACKFLIP": "后空翻", "BACKSTAB": "背刺", "BLADE_DANCE": "刀刃之舞", "BLADE_OF_INK": "墨之刃",
    "BLUR": "残影", "BOUNCING_FLASK": "弹跳药瓶", "BUBBLE_BUBBLE": "咕嘟冒泡",
    "BULLET_TIME": "子弹时间", "BURST": "爆发", "CALCULATED_GAMBLE": "计算下注",
    "CLOAK_AND_DAGGER": "斗篷与匕首", "CORROSIVE_WAVE": "腐蚀波", "DAGGER_SPRAY": "匕首雨",
    "DAGGER_THROW": "投掷匕首", "DASH": "冲刺", "DEADLY_POISON": "致命毒药", "DEFLECT": "偏折",
    "DODGE_AND_ROLL": "闪躲翻滚", "ECHOING_SLASH": "回响斩击", "ENVENOM": "涂毒",
    "ESCAPE_PLAN": "逃脱计划", "EXPERTISE": "独门技术", "EXPOSE": "暴露", "FAN_OF_KNIVES": "刀扇",
    "FINISHER": "终结技", "FLECHETTES": "飞镖", "FLICK_FLACK": "翻越撑击", "FOOTWORK": "灵动步法",
    "GRAND_FINALE": "华丽收场", "HAND_TRICK": "手上技法", "HAZE": "迷雾",
    "HIDDEN_DAGGERS": "隐秘匕首", "INFINITE_BLADES": "无尽刀刃", "KNIFE_TRAP": "刀刃陷阱",
    "LEADING_STRIKE": "先制打击", "LEG_SWEEP": "扫腿", "MALAISE": "萎靡",
    "MASTER_PLANNER": "谋划专家", "MEMENTO_MORI": "铭记死亡", "MIRAGE": "蜃景",
    "MURDER": "谋杀", "NEUTRALIZE": "中和", "NIGHTMARE": "夜魇", "NOXIOUS_FUMES": "毒雾",
    "OUTBREAK": "毒性爆发", "PHANTOM_BLADES": "幻影之刃", "PIERCING_WAIL": "尖啸",
    "PINPOINT": "精密瞄准", "POISONED_STAB": "带毒刺击", "POUNCE": "猛扑",
    "PRECISE_CUT": "精确切击", "PREDATOR": "猎杀者", "PREPARED": "早有准备",
    "REFLEX": "本能反应", "RICOCHET": "连续反弹", "SERPENT_FORM": "群蛇形态",
    "SHADOWMELD": "融入暗影", "SHADOW_STEP": "暗影步", "SIDESTEP": "侧步", "SKEWER": "串刺",
    "SLICE": "切割", "SNAKEBITE": "蛇咬", "SPEEDSTER": "速行者", "STORM_OF_STEEL": "钢铁风暴",
    "STRANGLE": "紧勒", "SUCKER_PUNCH": "突然一拳", "SUPPRESS": "压制", "SURVIVOR": "生存者",
    "TACTICIAN": "战术大师", "THE_HUNT": "狩猎", "TOOLS_OF_THE_TRADE": "必备工具",
    "TRACKING": "跟踪", "UNTOUCHABLE": "触不可及", "UP_MY_SLEEVE": "袖里乾坤",
    "WELL_LAID_PLANS": "计划妥当", "WRAITH_FORM": "幽魂形态",
}

REGIME_RECENCY_WEIGHT: dict[str, float] = {
    "explore_v45": 2.0,
    "sl_v44": 2.0,
    "sl_v43": 2.0,
    "clairvoyant_v41": 1.0,
    "no_sl_v3": 0.5,
    "no_sl_v2_oos": 0.5,
    "pre_sl_dev": 0.5,
}


def classify_regime(batch_name: str) -> str:
    if batch_name.startswith("20261229_"):
        return "explore_v45"
    if batch_name.startswith(("20261228_135239", "20261228_134638", "20261228_133412")):
        return "sl_v44"
    if batch_name.startswith("20261228_012146"):
        return "sl_v43"
    if batch_name.startswith("20261227_234510"):
        return "clairvoyant_v41"
    if batch_name.startswith(("20261227_125034", "20261227_110821")):
        return "no_sl_v3"
    if batch_name.startswith(("20261227_013615", "20261227_010802")):
        return "no_sl_v2_oos"
    if batch_name.startswith(("20261226_233614", "20261227_001133")):
        return "pre_sl_dev"
    return "explore_v45"


def base_card(cid: str) -> str:
    return cid.rstrip("+").strip().upper()


def _normalize_card_token(cid: str) -> str:
    s = cid.strip().upper()
    return s


def _remove_one_card(deck: list[str], target_id: str) -> bool:
    t_up = _normalize_card_token(target_id)
    if t_up in deck:
        deck.remove(t_up)
        return True
    tb = base_card(t_up)
    for i, c in enumerate(deck):
        if base_card(c) == tb:
            deck.pop(i)
            return True
    return False


def _upgrade_one_card(deck: list[str], target_id: str) -> bool:
    tb = base_card(target_id)
    for i, c in enumerate(deck):
        if base_card(c) == tb and not c.endswith("+"):
            deck[i] = f"{tb}+"
            return True
    return False


def replay_run_steps(
    batch_dir: pathlib.Path,
    seed: str,
    character: str,
    ascension: int,
    res_row: dict[str, Any] | None,
    max_steps_per_run: int = 28,
) -> tuple[dict[str, Any] | None, list[dict[str, Any]], dict[str, str]]:
    """Chronologically replay audit.jsonl to produce strictly causal step snapshots (zero future leakage)."""
    af = batch_dir / f"seed_{seed}_{character}_A{ascension}_audit.jsonl"
    lf = batch_dir / f"seed_{seed}_{character}_A{ascension}.log"
    if not af.exists():
        return None, [], {}

    victory: int | None = None
    if res_row is not None:
        if res_row.get("victory"):
            victory = 1
        elif res_row.get("outcome") == "defeat":
            victory = 0
        else:
            return None, [], {}
    else:
        if not lf.exists():
            return None, [], {}
        txt = lf.read_text(encoding="utf-8", errors="replace")
        if "Run failed with seed=" in txt:
            return None, [], {}
        if (
            "Victory! Run completed" in txt
            or "Run completed (" in txt
            or ("THE_ARCHITECT" in txt and ("继续" in txt or "Proceed" in txt))
        ):
            victory = 1
        elif "Defeat confirmed" in txt or "Player DIED in" in txt:
            victory = 0
        else:
            return None, [], {}

    regime = classify_regime(batch_dir.name)
    uid = f"{batch_dir.name}::{seed}"

    # Initial live state driven by CHARACTER_CONFIGS
    char_cfg = CHARACTER_CONFIGS.get(character, CHARACTER_CONFIGS["IRONCLAD"])
    act_index = 0  # 0-based (matches C# RunState.CurrentActIndex!)
    floor = 0
    hp = int(char_cfg["base_max_hp"])
    max_hp = int(char_cfg["base_max_hp"])
    gold = 99
    max_energy = 3
    act_boss_id = ""
    deck = list(char_cfg["starter_deck"])
    relics = set(char_cfg["starter_relics"])
    removal_fallback = char_cfg["removal_fallback"]

    cn_names: dict[str, str] = {}
    steps: list[dict[str, Any]] = []

    def capture_step(kind: str, dt: dict[str, Any]) -> None:
        explored = bool(dt.get("explored", False))
        prop_raw = dt.get("propensity", 1.0)
        try:
            propensity = float(prop_raw)
        except (TypeError, ValueError):
            propensity = 1.0
        if propensity <= 0.0 or not math.isfinite(propensity):
            propensity = 1.0
        steps.append({
            "run_uid": uid,
            "batch": batch_dir.name,
            "regime": regime,
            "victory": victory,
            "kind": kind,
            "act_index": act_index,
            "floor": floor,
            "hp": max(0, hp),
            "max_hp": max(1, max_hp),
            "gold": max(0, gold),
            "max_energy": max(1, max_energy),
            "act_boss_id": act_boss_id,
            "deck": list(deck),
            "relics": sorted(relics),
            "explored": explored,
            "propensity": propensity,
        })

    for ln in af.read_text(encoding="utf-8", errors="replace").splitlines():
        if not ln.strip():
            continue
        try:
            ev = json.loads(ln)
        except json.JSONDecodeError:
            continue

        k = ev.get("kind")
        dt = ev.get("data") or {}
        ev_act = int(ev.get("act", 0) or 0)
        ev_floor = int(ev.get("floor", 0) or 0)
        if ev_act > 0:
            act_index = max(0, ev_act - 1)
        if ev_floor > 0:
            floor = ev_floor

        if k == "turn_start":
            if dt.get("hp") is not None:
                hp = int(dt["hp"])
            if dt.get("max_hp"):
                max_hp = int(dt["max_hp"])
            if dt.get("max_energy") and int(dt["max_energy"]) > 0:
                max_energy = int(dt["max_energy"])
        elif k == "combat_end":
            if dt.get("end_hp") is not None:
                hp = int(dt["end_hp"])
            enc = str(dt.get("encounter", "") or "").upper()
            if enc.endswith("_BOSS"):
                act_boss_id = enc
        elif k == "route":
            if dt.get("hp") is not None:
                hp = int(dt["hp"])
            if dt.get("max_hp"):
                max_hp = int(dt["max_hp"])
            if dt.get("gold") is not None:
                gold = int(dt["gold"])
        elif k == "relic_delta":
            for r in dt.get("gained") or []:
                if r:
                    relics.add(str(r).upper())
            for r in dt.get("lost") or []:
                if r:
                    relics.discard(str(r).upper())
        elif k == "rest":
            if dt.get("hp") is not None:
                hp = int(dt["hp"])
            if dt.get("max_hp"):
                max_hp = int(dt["max_hp"])
            up_c = str(dt.get("upgraded_card", "") or "")
            if up_c:
                for tok in up_c.split(","):
                    if tok.strip():
                        _upgrade_one_card(deck, tok.strip())
        elif k == "card_select":
            intent = str(dt.get("intent", "") or "")
            picked = dt.get("picked") or []
            if intent == "RemoveOrTransformDeck":
                for cid in picked:
                    if cid:
                        _remove_one_card(deck, str(cid))
            elif intent == "UpgradeDeck":
                for cid in picked:
                    if cid:
                        _upgrade_one_card(deck, str(cid))
        elif k == "draft":
            if dt.get("hp") is not None:
                hp = int(dt["hp"])
            if dt.get("max_hp"):
                max_hp = int(dt["max_hp"])
            bid = str(dt.get("boss_id", "") or "").upper()
            if bid:
                act_boss_id = bid
            capture_step("draft", dt)
            ch = str(dt.get("chosen", "") or "")
            if ch and ch.upper() != "SKIP":
                deck.append(_normalize_card_token(ch))
        elif k == "shop":
            if dt.get("gold_before") is not None:
                gold = int(dt["gold_before"])
            capture_step("shop", dt)
            if dt.get("gold_after") is not None:
                gold = int(dt["gold_after"])
            for it in dt.get("items") or []:
                if not it.get("bought"):
                    continue
                ikind = str(it.get("kind", "") or "")
                iid = str(it.get("id", "") or "").upper()
                if ikind == "Card" and iid:
                    deck.append(iid)
                elif ikind == "Relic" and iid:
                    relics.add(iid)
                elif ikind == "CardRemoval":
                    for rem_id in removal_fallback:
                        if _remove_one_card(deck, rem_id):
                            break
        elif k == "choose_relic":
            capture_step("choose_relic", dt)
            ch = str(dt.get("chosen", "") or "").upper()
            if ch:
                relics.add(ch)
        elif k == "event":
            if dt.get("hp") is not None:
                hp = int(dt["hp"])
            if dt.get("max_hp"):
                max_hp = int(dt["max_hp"])
            if dt.get("gold") is not None:
                gold = int(dt["gold"])
            for opt in dt.get("options") or []:
                rid = str(opt.get("gain_relic", "") or "").upper()
                t = str(opt.get("title", "") or "")
                if rid and t and not any(x in t for x in ("拿上面", "拿中间", "拿下面", "继续")):
                    cn_names.setdefault(rid, t)
            capture_step("event", dt)

    if not steps:
        return None, [], cn_names

    if max_steps_per_run > 0 and len(steps) > max_steps_per_run:
        idxs = np.linspace(0, len(steps) - 1, max_steps_per_run, dtype=int)
        steps = [steps[int(i)] for i in sorted(set(idxs.tolist()))]

    run_meta = {
        "uid": uid,
        "batch": batch_dir.name,
        "regime": regime,
        "seed": seed,
        "victory": victory,
        "num_steps": len(steps),
    }
    return run_meta, steps, cn_names


def load_all_steps(
    character: str,
    ascension: int,
    max_steps_per_run: int = 28,
) -> tuple[list[dict[str, Any]], list[dict[str, Any]], dict[str, str]]:
    runs: list[dict[str, Any]] = []
    all_steps: list[dict[str, Any]] = []
    cn_map = dict(CURATED_CN)
    seen_uids: set[str] = set()
    suffix = f"_{character.lower()}_a{ascension}"

    for bdir in sorted(BENCH_ROOT.iterdir()):
        if not bdir.is_dir() or suffix not in bdir.name.lower():
            continue
        if bdir.name.startswith(("20261228_011430", "20261228_011805")):
            continue
        audits = list(bdir.glob(f"*_{character}_A{ascension}_audit.jsonl"))
        res_file = bdir / "results.jsonl"
        res_map: dict[str, dict[str, Any]] = {}
        if res_file.exists():
            for ln in res_file.read_text(encoding="utf-8", errors="replace").splitlines():
                if not ln.strip():
                    continue
                try:
                    r = json.loads(ln)
                    res_map[r["seed"]] = r
                except json.JSONDecodeError:
                    continue
        if len(res_map) < 10 and len(audits) < 15:
            continue

        seeds = sorted(set(res_map.keys()) | {
            af.name.replace("seed_", "").replace(f"_{character}_A{ascension}_audit.jsonl", "")
            for af in audits
        })
        for s in seeds:
            uid = f"{bdir.name}::{s}"
            if uid in seen_uids:
                continue
            rmeta, rsteps, names = replay_run_steps(bdir, s, character, ascension, res_map.get(s), max_steps_per_run)
            if rmeta is None or not rsteps:
                continue
            seen_uids.add(uid)
            runs.append(rmeta)
            all_steps.extend(rsteps)
            for k, v in names.items():
                cn_map.setdefault(k, v)

    return runs, all_steps, cn_map


def compute_sample_weights(runs: list[dict[str, Any]], steps: list[dict[str, Any]], ips_clip: float) -> np.ndarray:
    steps_by_run: dict[str, list[int]] = collections.defaultdict(list)
    for i, st in enumerate(steps):
        steps_by_run[st["run_uid"]].append(i)

    w = np.zeros(len(steps), dtype=np.float64)
    for uid, idxs in steps_by_run.items():
        reg = steps[idxs[0]]["regime"]
        reg_w = REGIME_RECENCY_WEIGHT.get(reg, 1.0)
        raw = np.empty(len(idxs), dtype=np.float64)
        for j, si in enumerate(idxs):
            st = steps[si]
            if st["explored"] and st["propensity"] < 0.9999 and ips_clip > 1.0:
                raw[j] = min(ips_clip, 1.0 / max(st["propensity"], 1e-3))
            else:
                raw[j] = 1.0
        # Normalize per-run sum so every run contributes balanced weight equal to reg_w
        raw_sum = float(raw.sum())
        if raw_sum > 0:
            raw = raw * (reg_w / raw_sum)
        for j, si in enumerate(idxs):
            w[si] = raw[j]

    # Global rescale so sum(w) == num_runs (keeps lambda scale aligned with run count)
    w_sum = float(w.sum())
    if w_sum > 0 and runs:
        w = w * (len(runs) / w_sum)
    return w


def build_step_features(
    steps: list[dict[str, Any]],
    min_card_freq: int,
    min_relic_freq: int,
    char_cfg: dict[str, Any] | None = None,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, list[str], list[int], dict[str, Any]]:
    cfg = char_cfg or CHARACTER_CONFIGS["IRONCLAD"]
    synergy_schema = str(cfg["synergy_schema"])
    synergy_names = list(cfg["synergy_names"])
    synergy_sets_fs = {k: frozenset(v) for k, v in cfg["synergy_sets"].items()}
    base_max_hp = float(cfg["base_max_hp"])

    card_runs: dict[str, set[str]] = collections.defaultdict(set)
    relic_runs: dict[str, set[str]] = collections.defaultdict(set)
    boss_runs: dict[str, set[str]] = collections.defaultdict(set)
    regimes = sorted({st["regime"] for st in steps})

    for st in steps:
        uid = st["run_uid"]
        for c in st["deck"]:
            card_runs[base_card(c)].add(uid)
        for rel in st["relics"]:
            relic_runs[rel.upper()].add(uid)
        if st["act_boss_id"]:
            boss_runs[st["act_boss_id"].upper()].add(uid)

    card_vocab = sorted(c for c, s in card_runs.items() if len(s) >= min_card_freq)
    relic_vocab = sorted(r for r, s in relic_runs.items() if len(s) >= min_relic_freq)
    boss_vocab = sorted(b for b, s in boss_runs.items() if len(s) >= 10)

    scaled_names = MACRO_NAMES + synergy_names
    feature_names = (
        scaled_names
        + [f"card:{c}" for c in card_vocab]
        + [f"relic:{r}" for r in relic_vocab]
        + [f"boss:{b}" for b in boss_vocab]
        + [f"regime:{reg}" for reg in regimes]
    )

    n = len(steps)
    d = len(feature_names)
    X = np.zeros((n, d), dtype=np.float32)
    y = np.array([st["victory"] for st in steps], dtype=np.float32)
    run_uids = np.array([st["run_uid"] for st in steps], dtype=object)

    macro_n = len(MACRO_NAMES)
    syn_n = len(synergy_names)
    scaled_n = macro_n + syn_n

    card_idx = {c: i + scaled_n for i, c in enumerate(card_vocab)}
    rel_off = scaled_n + len(card_vocab)
    rel_idx = {r: i + rel_off for i, r in enumerate(relic_vocab)}
    boss_off = rel_off + len(relic_vocab)
    boss_idx = {b: i + boss_off for i, b in enumerate(boss_vocab)}
    reg_off = boss_off + len(boss_vocab)
    reg_idx = {reg: i + reg_off for i, reg in enumerate(regimes)}

    curse_set = synergy_sets_fs["curse_ids"]
    heal_set = synergy_sets_fs["heal_relics"]

    # Ironclad v1 sets
    ex_set = synergy_sets_fs.get("exhaust_enablers", frozenset())
    selfhp_set = synergy_sets_fs.get("self_hp_cards", frozenset())
    mh_set = synergy_sets_fs.get("multihit_cards", frozenset())
    str_set = synergy_sets_fs.get("str_sources", frozenset())
    hc_set = synergy_sets_fs.get("high_cost_cards", frozenset())
    vuln_set = synergy_sets_fs.get("vuln_cards", frozenset())
    ratk_set = synergy_sets_fs.get("real_attacks", frozenset())

    # Silent v1 sets
    shiv_gen_set = synergy_sets_fs.get("shiv_generators", frozenset())
    shiv_scl_set = synergy_sets_fs.get("shiv_scalers", frozenset())
    poi_src_set = synergy_sets_fs.get("poison_sources", frozenset())
    poi_amp_set = synergy_sets_fs.get("poison_amplifiers", frozenset())
    disc_enab_set = synergy_sets_fs.get("discard_enablers", frozenset())
    disc_pay_set = synergy_sets_fs.get("discard_payoffs", frozenset())
    wv_src_set = synergy_sets_fs.get("weak_vuln_sources", frozenset())
    pay_atk_set = synergy_sets_fs.get("payoff_attacks", frozenset())
    draw_hc_set = synergy_sets_fs.get("draw_and_highcost_cards", frozenset())
    dex_src_set = synergy_sets_fs.get("dex_sources", frozenset())
    blk_skill_set = synergy_sets_fs.get("block_skills", frozenset())

    feat_run_sets: list[set[str]] = [set() for _ in range(d)]

    for i, st in enumerate(steps):
        deck: list[str] = st["deck"]
        relics: list[str] = st["relics"]
        dlen = len(deck)
        d_denom = max(1.0, float(dlen))
        act_norm = float(st["act_index"]) / 2.0
        floor_norm = float(st["floor"]) / 50.0
        hp_ratio = min(1.0, max(0.0, float(st["hp"]) / max(1.0, float(st["max_hp"]))))
        max_hp_norm = (float(st["max_hp"]) - base_max_hp) / 30.0
        gold_norm = min(max(0.0, float(st["gold"])), 500.0) / 200.0
        max_e = float(st["max_energy"])

        up_cnt = 0
        strikes = 0
        defends = 0
        curses = 0
        ex_enablers = 0
        has_fnp = False
        has_de = False
        self_hp_cards = 0
        has_rupture = False
        multihit_cards = 0
        str_sources = 0
        high_cost_cards = 0
        vuln_cards = 0
        real_attacks = 0

        shiv_gen = 0
        shiv_scl = 0
        poi_src = 0
        poi_amp = 0
        disc_enab = 0
        disc_pay = 0
        wv_src = 0
        pay_atk = 0
        draw_hc = 0
        dex_src = 0
        blk_skills = 0

        for raw_c in deck:
            if raw_c.endswith("+"):
                up_cnt += 1
            bc = base_card(raw_c)
            if bc.startswith("STRIKE_"):
                strikes += 1
            if bc.startswith("DEFEND_"):
                defends += 1
            if bc in curse_set:
                curses += 1
            if synergy_schema == "silent_v1":
                if bc in shiv_gen_set:
                    shiv_gen += 1
                if bc in shiv_scl_set:
                    shiv_scl += 1
                if bc in poi_src_set:
                    poi_src += 1
                if bc in poi_amp_set:
                    poi_amp += 1
                if bc in disc_enab_set:
                    disc_enab += 1
                if bc in disc_pay_set:
                    disc_pay += 1
                if bc in wv_src_set:
                    wv_src += 1
                if bc in pay_atk_set:
                    pay_atk += 1
                if bc in draw_hc_set:
                    draw_hc += 1
                if bc in dex_src_set:
                    dex_src += 1
                if bc in blk_skill_set:
                    blk_skills += 1
            else:
                if bc in ex_set:
                    ex_enablers += 1
                if bc == "FEEL_NO_PAIN":
                    has_fnp = True
                if bc == "DARK_EMBRACE":
                    has_de = True
                if bc in selfhp_set:
                    self_hp_cards += 1
                if bc == "RUPTURE":
                    has_rupture = True
                if bc in mh_set:
                    multihit_cards += 1
                if bc in str_set:
                    str_sources += 1
                if bc in hc_set:
                    high_cost_cards += 1
                if bc in vuln_set:
                    vuln_cards += 1
                if bc in ratk_set:
                    real_attacks += 1
            ci = card_idx.get(bc)
            if ci is not None:
                X[i, ci] += 1.0

        heal_relics = 0
        seen_relics: set[str] = set()
        for rel in relics:
            ru = rel.upper()
            if not ru or ru in seen_relics:
                continue
            seen_relics.add(ru)
            if ru in heal_set:
                heal_relics += 1
            if synergy_schema == "silent_v1":
                if ru in shiv_gen_set:
                    shiv_gen += 1
                if ru in shiv_scl_set:
                    shiv_scl += 1
                if ru in poi_src_set:
                    poi_src += 1
                if ru in poi_amp_set:
                    poi_amp += 1
                if ru in disc_enab_set:
                    disc_enab += 1
                if ru in disc_pay_set:
                    disc_pay += 1
                if ru in wv_src_set:
                    wv_src += 1
                if ru in dex_src_set:
                    dex_src += 1
            else:
                if ru in str_set:
                    str_sources += 1
            ri = rel_idx.get(ru)
            if ri is not None:
                X[i, ri] = 1.0

        # 13 macro features
        X[i, 0] = act_norm
        X[i, 1] = floor_norm
        X[i, 2] = hp_ratio
        X[i, 3] = max_hp_norm
        X[i, 4] = gold_norm
        X[i, 5] = float(dlen)
        X[i, 6] = float(up_cnt)
        X[i, 7] = float(up_cnt) / d_denom
        X[i, 8] = float(strikes)
        X[i, 9] = float(defends)
        X[i, 10] = float(curses)
        X[i, 11] = float(len(seen_relics))
        X[i, 12] = max_e

        # 8 explicit synergy cross-features
        if synergy_schema == "silent_v1":
            X[i, 13] = float(min(shiv_gen, 6)) * float(min(shiv_scl, 4))
            X[i, 14] = float(min(poi_src, 6)) * float(min(poi_amp, 4))
            X[i, 15] = float(min(disc_enab, 6)) * float(min(disc_pay, 4))
            X[i, 16] = float(min(wv_src, 5)) * float(min(pay_atk, 6))
            X[i, 17] = hp_ratio * float(min(heal_relics, 4))
            X[i, 18] = floor_norm * (15.0 / max(10.0, float(dlen)))
            X[i, 19] = max(0.0, max_e - 3.0) * float(min(draw_hc, 6))
            X[i, 20] = float(min(dex_src, 4)) * float(min(blk_skills, 8))
        else:
            X[i, 13] = float(min(ex_enablers, 6)) * (1.0 if has_fnp else 0.0)
            X[i, 14] = float(min(ex_enablers, 6)) * (1.0 if has_de else 0.0)
            X[i, 15] = float(min(self_hp_cards, 5)) * (1.0 if has_rupture else 0.0)
            X[i, 16] = float(min(multihit_cards, 6)) * float(min(str_sources, 4))
            X[i, 17] = hp_ratio * float(min(heal_relics, 4))
            X[i, 18] = floor_norm * (15.0 / max(10.0, float(dlen)))
            X[i, 19] = max(0.0, max_e - 3.0) * float(min(high_cost_cards, 6))
            X[i, 20] = float(min(vuln_cards, 4)) * float(min(real_attacks, 8))

        bid = st["act_boss_id"].upper()
        bi = boss_idx.get(bid)
        if bi is not None:
            X[i, bi] = 1.0
        X[i, reg_idx[st["regime"]]] = 1.0

        uid = st["run_uid"]
        nz = np.flatnonzero(X[i])
        for j in nz:
            feat_run_sets[int(j)].add(uid)

    feature_run_counts = [len(s) for s in feat_run_sets]
    meta = {
        "regimes": regimes,
        "card_vocab": card_vocab,
        "relic_vocab": relic_vocab,
        "boss_vocab": boss_vocab,
        "macro_count": macro_n,
        "synergy_count": syn_n,
        "scaled_count": scaled_n,
        "regime_offset": reg_off,
        "synergy_schema": synergy_schema,
        "base_max_hp": int(base_max_hp),
    }
    return X, y, run_uids, feature_names, feature_run_counts, meta


def sigmoid(z: np.ndarray) -> np.ndarray:
    return 1.0 / (1.0 + np.exp(-np.clip(z, -30.0, 30.0)))


def silu(x: np.ndarray) -> np.ndarray:
    return x * sigmoid(x)


def silu_grad(x: np.ndarray) -> np.ndarray:
    s = sigmoid(x)
    return s * (1.0 + x * (1.0 - s))


def roc_auc(y_true: np.ndarray, y_score: np.ndarray) -> float:
    pos = y_score[y_true == 1]
    neg = y_score[y_true == 0]
    if len(pos) == 0 or len(neg) == 0:
        return 0.5
    order = np.argsort(y_score)
    ranks = np.empty_like(order, dtype=np.float64)
    sorted_s = y_score[order]
    i = 0
    n = len(y_score)
    while i < n:
        j = i
        while j + 1 < n and sorted_s[j + 1] == sorted_s[i]:
            j += 1
        avg_rank = 0.5 * (i + j) + 1.0
        ranks[order[i:j + 1]] = avg_rank
        i = j + 1
    rank_sum_pos = np.sum(ranks[y_true == 1])
    return float((rank_sum_pos - len(pos) * (len(pos) + 1) / 2.0) / (len(pos) * len(neg)))


def weighted_log_loss(y_true: np.ndarray, y_prob: np.ndarray, w: np.ndarray | None = None) -> float:
    p = np.clip(y_prob, 1e-6, 1.0 - 1e-6)
    losses = -(y_true * np.log(p) + (1.0 - y_true) * np.log(1.0 - p))
    if w is None:
        return float(np.mean(losses))
    ws = max(float(np.sum(w)), 1e-9)
    return float(np.sum(w * losses) / ws)


def weighted_brier(y_true: np.ndarray, y_prob: np.ndarray, w: np.ndarray | None = None) -> float:
    err2 = (y_true - y_prob) ** 2
    if w is None:
        return float(np.mean(err2))
    ws = max(float(np.sum(w)), 1e-9)
    return float(np.sum(w * err2) / ws)


def weighted_mean_std(X: np.ndarray, w: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    ws = max(float(np.sum(w)), 1e-9)
    mu = np.sum(X * w[:, None], axis=0) / ws
    var = np.sum(((X - mu) ** 2) * w[:, None], axis=0) / ws
    sd = np.maximum(np.sqrt(np.maximum(var, 0.0)), 1e-4)
    return mu.astype(np.float32), sd.astype(np.float32)


def fit_weighted_logistic_l2(
    X: np.ndarray,
    y: np.ndarray,
    w_sample: np.ndarray,
    lam: float = 25.0,
    steps: int = 25,
    penalty_mask: np.ndarray | None = None,
) -> tuple[np.ndarray, float]:
    n, d = X.shape
    X64 = X.astype(np.float64)
    y64 = y.astype(np.float64)
    ws = w_sample.astype(np.float64)
    w_sum = max(float(ws.sum()), 1e-6)
    mean_y = float(np.clip(np.sum(ws * y64) / w_sum, 1e-4, 1.0 - 1e-4))
    w = np.zeros(d, dtype=np.float64)
    b = float(math.log(mean_y / (1.0 - mean_y)))
    pm = np.ones(d, dtype=np.float64) if penalty_mask is None else penalty_mask.astype(np.float64)
    reg_vec = lam * pm

    for _ in range(steps):
        z = X64 @ w + b
        p = sigmoid(z)
        resid = ws * (p - y64)
        g_w = X64.T @ resid + reg_vec * w
        g_b = float(np.sum(resid))
        s = ws * p * (1.0 - p) + 1e-7

        H = np.empty((d + 1, d + 1), dtype=np.float64)
        Xs = X64 * s[:, None]
        H[:d, :d] = X64.T @ Xs + np.diag(reg_vec + 1e-5)
        hb = X64.T @ s
        H[:d, d] = hb
        H[d, :d] = hb
        H[d, d] = float(np.sum(s)) + 1e-5
        g = np.append(g_w, g_b)

        try:
            delta = np.linalg.solve(H, g)
        except np.linalg.LinAlgError:
            H[:d, :d] += np.eye(d) * 1e-3
            try:
                delta = np.linalg.solve(H, g)
            except np.linalg.LinAlgError:
                break
        w -= delta[:d]
        b -= delta[d]
        if float(np.linalg.norm(delta)) < 1e-6:
            break

    return w.astype(np.float32), float(b)


def predict_mlp(params: dict[str, Any], X: np.ndarray) -> np.ndarray:
    a1 = silu(X @ params["W1"] + params["b1"])
    a2 = silu(a1 @ params["W2"] + params["b2"])
    logits = a2 @ params["W3"] + params["b3"] + X @ params["W_skip"]
    return sigmoid(logits).reshape(-1)


def fit_residual_mlp_weighted(
    X_tr: np.ndarray,
    y_tr: np.ndarray,
    w_tr: np.ndarray,
    X_va: np.ndarray,
    y_va: np.ndarray,
    w_va: np.ndarray,
    seed: int = 42,
    h1: int = 48,
    h2: int = 16,
    wd: float = 0.35,
    lr: float = 0.0025,
    epochs: int = 60,
    dropout: float = 0.45,
) -> dict[str, Any]:
    rng = np.random.default_rng(seed)
    n, d = X_tr.shape
    w_mean = float(np.clip(np.sum(w_tr * y_tr) / max(float(w_tr.sum()), 1e-6), 1e-4, 1.0 - 1e-4))

    params = {
        "W1": (rng.standard_normal((d, h1)) * math.sqrt(2.0 / d)).astype(np.float32),
        "b1": np.zeros(h1, dtype=np.float32),
        "W2": (rng.standard_normal((h1, h2)) * math.sqrt(2.0 / h1)).astype(np.float32),
        "b2": np.zeros(h2, dtype=np.float32),
        "W3": (rng.standard_normal((h2, 1)) * 0.08).astype(np.float32),
        "b3": np.array([math.log(w_mean / (1.0 - w_mean))], dtype=np.float32),
        "W_skip": np.zeros((d, 1), dtype=np.float32),
    }
    m = {k: np.zeros_like(v) for k, v in params.items()}
    v = {k: np.zeros_like(v) for k, v in params.items()}

    best_loss = weighted_log_loss(y_va, predict_mlp(params, X_va), w_va)
    best_params = {k: val.copy() for k, val in params.items()}
    beta1, beta2, eps = 0.9, 0.999, 1e-8
    batch_size = min(512, n)
    step_t = 0
    patience = 12
    bad = 0

    for ep in range(epochs):
        cur_lr = lr * 0.5 * (1.0 + math.cos(math.pi * ep / epochs))
        perm = rng.permutation(n)
        for st in range(0, n, batch_size):
            idx = perm[st:st + batch_size]
            xb = X_tr[idx]
            yb = y_tr[idx].reshape(-1, 1)
            wb = w_tr[idx].reshape(-1, 1)
            wb_sum = max(float(wb.sum()), 1e-6)

            z1 = xb @ params["W1"] + params["b1"]
            a1 = silu(z1)
            if dropout > 0:
                mask1 = (rng.random(a1.shape) >= dropout).astype(np.float32) / (1.0 - dropout)
                a1d = a1 * mask1
            else:
                mask1 = 1.0
                a1d = a1

            z2 = a1d @ params["W2"] + params["b2"]
            a2 = silu(z2)
            logits = a2 @ params["W3"] + params["b3"] + xb @ params["W_skip"]
            probs = sigmoid(logits)

            dlogits = (wb * (probs - yb)) / wb_sum
            grads = {
                "W_skip": xb.T @ dlogits,
                "W3": a2.T @ dlogits,
                "b3": np.sum(dlogits, axis=0),
            }
            da2 = dlogits @ params["W3"].T
            dz2 = da2 * silu_grad(z2)
            grads["W2"] = a1d.T @ dz2
            grads["b2"] = np.sum(dz2, axis=0)
            da1 = (dz2 @ params["W2"].T) * mask1
            dz1 = da1 * silu_grad(z1)
            grads["W1"] = xb.T @ dz1
            grads["b1"] = np.sum(dz1, axis=0)

            step_t += 1
            for k in params:
                g = grads[k]
                if k.startswith("W"):
                    params[k] -= cur_lr * wd * params[k]
                m[k] = beta1 * m[k] + (1.0 - beta1) * g
                v[k] = beta2 * v[k] + (1.0 - beta2) * (g * g)
                mhat = m[k] / (1.0 - beta1 ** step_t)
                vhat = v[k] / (1.0 - beta2 ** step_t)
                params[k] -= cur_lr * mhat / (np.sqrt(vhat) + eps)

        va_p = predict_mlp(params, X_va)
        vl = weighted_log_loss(y_va, va_p, w_va)
        if vl < best_loss - 1e-4:
            best_loss = vl
            best_params = {k: val.copy() for k, val in params.items()}
            bad = 0
        else:
            bad += 1
            if bad >= patience:
                break

    return best_params


def make_stratified_group_folds(
    runs: list[dict[str, Any]],
    run_uids: np.ndarray,
    k: int = 5,
    seed: int = 2026,
) -> list[np.ndarray]:
    """Partition unique runs stratified by victory, then map all steps of each run to its fold."""
    rng = np.random.default_rng(seed)
    pos_runs = [r["uid"] for r in runs if r["victory"] == 1]
    neg_runs = [r["uid"] for r in runs if r["victory"] == 0]
    rng.shuffle(pos_runs)
    rng.shuffle(neg_runs)

    uid_to_fold: dict[str, int] = {}
    for i, uid in enumerate(pos_runs):
        uid_to_fold[uid] = i % k
    for i, uid in enumerate(neg_runs):
        uid_to_fold[uid] = i % k

    folds: list[list[int]] = [[] for _ in range(k)]
    for si, uid in enumerate(run_uids):
        folds[uid_to_fold[str(uid)]].append(si)
    return [np.array(f, dtype=np.int64) for f in folds]


def main() -> None:
    parser = argparse.ArgumentParser(description="Train zero-leak step-level Overworld Value Model V_theta(s_t).")
    parser.add_argument("--character", default="IRONCLAD")
    parser.add_argument("--ascension", type=int, default=10)
    parser.add_argument("--out-model", default=None)
    parser.add_argument("--out-report", default=None)
    parser.add_argument("--min-card-freq", type=int, default=15)
    parser.add_argument("--min-relic-freq", type=int, default=12)
    parser.add_argument("--ips-clip", type=float, default=4.0)
    parser.add_argument("--max-steps-per-run", type=int, default=28)
    args = parser.parse_args()

    t0 = time.time()
    character = args.character.upper()
    if character not in CHARACTER_CONFIGS:
        raise SystemExit(f"Unsupported character '{character}'. Configured: {sorted(CHARACTER_CONFIGS)}")
    char_cfg = CHARACTER_CONFIGS[character]
    out_model_path = pathlib.Path(args.out_model) if args.out_model else OUT_DIR / f"overworld_value_{character.lower()}.json"
    out_report_path = pathlib.Path(args.out_report) if args.out_report else OUT_DIR / f"overworld_value_{character.lower()}_report.md"
    out_model_path.parent.mkdir(parents=True, exist_ok=True)
    out_report_path.parent.mkdir(parents=True, exist_ok=True)

    runs, steps, cn_map = load_all_steps(character, args.ascension, args.max_steps_per_run)
    if len(runs) < 10 or len(steps) < 50:
        raise SystemExit(f"Insufficient training data: runs={len(runs)}, steps={len(steps)}")

    print(f"Loaded {len(runs)} valid {character} A{args.ascension} runs -> {len(steps)} causal step snapshots across {len({r['batch'] for r in runs})} batch(es).")
    reg_counts = collections.Counter(r["regime"] for r in runs)
    for reg in sorted(reg_counts):
        sub = [r for r in runs if r["regime"] == reg]
        wr = sum(r["victory"] for r in sub) / max(1, len(sub))
        print(f"  regime={reg:<16} runs={len(sub):<4} win_rate={wr*100:.1f}% recency_w={REGIME_RECENCY_WEIGHT.get(reg, 1.0)}")

    sample_w = compute_sample_weights(runs, steps, args.ips_clip)
    X, y, run_uids, feat_names, feat_run_counts, meta = build_step_features(steps, args.min_card_freq, args.min_relic_freq, char_cfg)
    n, d = X.shape
    macro_n = meta["macro_count"]
    syn_n = meta["synergy_count"]
    scaled_n = meta["scaled_count"]
    reg_off = meta["regime_offset"]
    regimes = meta["regimes"]
    print(f"Step feature matrix: X={X.shape}, macro={macro_n}, synergy={syn_n}, cards={len(meta['card_vocab'])}, relics={len(meta['relic_vocab'])}, bosses={len(meta['boss_vocab'])}, regimes={regimes}")

    folds = make_stratified_group_folds(runs, run_uids, k=5, seed=2026)

    # Sanity verify zero run leakage across folds
    seen_fold_runs: set[str] = set()
    for f in folds:
        fr = {str(run_uids[i]) for i in f}
        assert seen_fold_runs.isdisjoint(fr), "GroupKFold leak detected!"
        seen_fold_runs |= fr

    # Baseline 0: Regime-only weighted LR
    oof_b0 = np.zeros(n, dtype=np.float64)
    for fi in range(5):
        va = folds[fi]
        tr = np.concatenate([folds[j] for j in range(5) if j != fi])
        w0, b0 = fit_weighted_logistic_l2(X[tr, reg_off:], y[tr], sample_w[tr], lam=1.0)
        oof_b0[va] = sigmoid(X[va, reg_off:] @ w0 + b0)

    # Model 1: Weighted L2 Logistic Regression (CV lambda grid)
    best_lam = 25.0
    best_ll = float("inf")
    oof_lr = np.zeros(n, dtype=np.float64)
    for lam in (10.0, 25.0, 50.0, 100.0):
        oof_tmp = np.zeros(n, dtype=np.float64)
        for fi in range(5):
            va = folds[fi]
            tr = np.concatenate([folds[j] for j in range(5) if j != fi])
            mu = np.zeros(d, dtype=np.float32)
            sd = np.ones(d, dtype=np.float32)
            mu[:scaled_n], sd[:scaled_n] = weighted_mean_std(X[tr, :scaled_n], sample_w[tr])
            Xtr_s = (X[tr] - mu) / sd
            Xva_s = (X[va] - mu) / sd
            pm = np.ones(d, dtype=np.float64)
            pm[reg_off:] = 0.05
            w, b = fit_weighted_logistic_l2(Xtr_s, y[tr], sample_w[tr], lam=lam, penalty_mask=pm)
            oof_tmp[va] = sigmoid(Xva_s @ w + b)
        ll = weighted_log_loss(y, oof_tmp, sample_w)
        print(f"  LR lambda={lam:<5} -> GroupOOF AUC={roc_auc(y, oof_tmp):.4f} wLL={ll:.4f} wBrier={weighted_brier(y, oof_tmp, sample_w):.4f}")
        if ll < best_ll:
            best_ll = ll
            best_lam = lam
            oof_lr = oof_tmp

    # Model 2: 5-Fold Weighted Residual MLP (stores per-fold scaler_mean/std for exact C# replay)
    oof_mlp = np.zeros(n, dtype=np.float64)
    mlp_fold_weights: list[dict[str, Any]] = []
    for fi in range(5):
        va = folds[fi]
        tr = np.concatenate([folds[j] for j in range(5) if j != fi])
        mu_f = np.zeros(d, dtype=np.float32)
        sd_f = np.ones(d, dtype=np.float32)
        mu_f[:scaled_n], sd_f[:scaled_n] = weighted_mean_std(X[tr, :scaled_n], sample_w[tr])
        Xtr_s = (X[tr] - mu_f) / sd_f
        Xva_s = (X[va] - mu_f) / sd_f
        params = fit_residual_mlp_weighted(Xtr_s, y[tr], sample_w[tr], Xva_s, y[va], sample_w[va], seed=200 + fi)
        oof_mlp[va] = predict_mlp(params, Xva_s)
        mlp_fold_weights.append({
            "scaler_mean": [round(float(x), 6) for x in mu_f[:scaled_n]],
            "scaler_std": [round(float(x), 6) for x in sd_f[:scaled_n]],
            **{k: [[round(float(val), 6) for val in row] for row in v] if v.ndim == 2 else [round(float(val), 6) for val in v] for k, v in params.items()},
        })

    # Optimize blend weight on OOF weighted LogLoss
    best_blend_w = 1.0
    best_blend_ll = float("inf")
    for bw in (1.0, 0.75, 0.5, 0.25, 0.0):
        pred_b = bw * oof_lr + (1.0 - bw) * oof_mlp
        ll_b = weighted_log_loss(y, pred_b, sample_w)
        if ll_b < best_blend_ll:
            best_blend_ll = ll_b
            best_blend_w = bw
    oof_blend = best_blend_w * oof_lr + (1.0 - best_blend_w) * oof_mlp

    # Full-fit LR for C# linear head & controlled marginal analysis
    mu_full = np.zeros(d, dtype=np.float32)
    sd_full = np.ones(d, dtype=np.float32)
    mu_full[:scaled_n], sd_full[:scaled_n] = weighted_mean_std(X[:, :scaled_n], sample_w)
    X_full_s = (X - mu_full) / sd_full
    pm = np.ones(d, dtype=np.float64)
    pm[reg_off:] = 0.05
    w_full, b_full = fit_weighted_logistic_l2(X_full_s, y, sample_w, lam=best_lam, penalty_mask=pm)

    latest_mask = np.array([REGIME_RECENCY_WEIGHT.get(st["regime"], 2.0) >= 2.0 for st in steps])

    def summarize(name: str, preds: np.ndarray) -> dict[str, float]:
        # Run-level average AUC (aggregates step predictions within each run_uid)
        run_y: list[float] = []
        run_p: list[float] = []
        by_run: dict[str, list[int]] = collections.defaultdict(list)
        for idx_s, u in enumerate(run_uids):
            by_run[str(u)].append(idx_s)
        for u, idxs in by_run.items():
            run_y.append(float(y[idxs[0]]))
            run_p.append(float(np.mean(preds[idxs])))
        res = {
            "step_auc": round(roc_auc(y, preds), 4),
            "step_logloss": round(weighted_log_loss(y, preds, sample_w), 4),
            "step_brier": round(weighted_brier(y, preds, sample_w), 4),
            "run_auc": round(roc_auc(np.array(run_y), np.array(run_p)), 4),
            "latest_auc": round(roc_auc(y[latest_mask], preds[latest_mask]), 4) if latest_mask.sum() >= 50 else 0.0,
            "latest_logloss": round(weighted_log_loss(y[latest_mask], preds[latest_mask], sample_w[latest_mask]), 4) if latest_mask.sum() >= 50 else 0.0,
        }
        print(f"  [{name:<20}] StepAUC={res['step_auc']:.4f} wLL={res['step_logloss']:.4f} RunAUC={res['run_auc']:.4f} | Latest AUC={res['latest_auc']:.4f} LL={res['latest_logloss']:.4f}")
        return res

    metrics = {
        "baseline_regime_only": summarize("Baseline(Regime)", oof_b0),
        "logistic_l2": summarize(f"LR(lam={best_lam:g})", oof_lr),
        "residual_mlp": summarize("ResidualMLP", oof_mlp),
        "blended_ensemble": summarize(f"Blend(lr={best_blend_w:.2f})", oof_blend),
    }

    # Latest regime anchor
    target_reg = regimes[-1]
    for cand_reg in ("explore_v45", "sl_v44", "sl_v43"):
        if cand_reg in regimes:
            target_reg = cand_reg
            break

    base_vec = np.average(X_full_s, axis=0, weights=sample_w).copy()
    for ri, reg in enumerate(regimes):
        base_vec[reg_off + ri] = 1.0 if reg == target_reg else 0.0
    p0 = float(sigmoid(np.array([float(base_vec @ w_full + b_full)]))[0])

    card_effects = []
    relic_effects = []
    for fi, fname in enumerate(feat_names):
        w_val = float(w_full[fi])
        vec1 = base_vec.copy()
        vec1[fi] += 1.0
        dp = float(sigmoid(np.array([float(vec1 @ w_full + b_full)]))[0]) - p0
        if fname.startswith("card:"):
            cid = fname[5:]
            card_effects.append((dp, w_val, feat_run_counts[fi], cid, cn_map.get(cid, cid)))
        elif fname.startswith("relic:"):
            rid = fname[6:]
            relic_effects.append((dp, w_val, feat_run_counts[fi], rid, cn_map.get(rid, rid)))
    card_effects.sort(reverse=True)
    relic_effects.sort(reverse=True)

    # 5-quantile calibration on blended ensemble
    bins = np.quantile(oof_blend, [0.0, 0.2, 0.4, 0.6, 0.8, 1.0])
    calib_rows = []
    for bi in range(5):
        lo, hi = bins[bi], bins[bi + 1]
        mask = (oof_blend >= lo) & (oof_blend <= hi if bi == 4 else oof_blend < hi)
        if mask.sum() > 0:
            ws = sample_w[mask]
            w_pred = float(np.sum(ws * oof_blend[mask]) / max(float(ws.sum()), 1e-9))
            w_real = float(np.sum(ws * y[mask]) / max(float(ws.sum()), 1e-9))
            calib_rows.append((bi + 1, int(mask.sum()), w_pred, w_real))

    artifact = {
        "version": "overworld_value_v1_step",
        "created_at": datetime.datetime.now().isoformat(timespec="seconds"),
        "character": character,
        "ascension": args.ascension,
        "synergy_schema": meta["synergy_schema"],
        "base_max_hp": meta["base_max_hp"],
        "num_runs": len(runs),
        "num_steps": n,
        "macro_count": macro_n,
        "synergy_count": syn_n,
        "scaled_count": scaled_n,
        "latest_regime": target_reg,
        "base_win_prob": round(p0, 4),
        "best_lambda": best_lam,
        "blend_lr_weight": best_blend_w,
        "metrics": metrics,
        "synergy_sets": char_cfg["synergy_sets"],
        "feature_names": feat_names,
        "feature_run_counts": feat_run_counts,
        "scaler_mean": [round(float(x), 6) for x in mu_full],
        "scaler_std": [round(float(x), 6) for x in sd_full],
        "linear_weights": [round(float(x), 6) for x in w_full],
        "linear_bias": round(float(b_full), 6),
        "mlp_folds": mlp_fold_weights,
    }
    out_model_path.write_text(json.dumps(artifact, ensure_ascii=False), encoding="utf-8")

    lines = [
        f"# {character} A{args.ascension} 严格零泄漏步级局外价值模型报告（`v1_step`）",
        "",
        f"- **训练样本**：`{len(runs)}` 局有效完赛局 -> **`{n}`** 个因果步级状态（覆盖 `{len({r['batch'] for r in runs})}` 个批次，最新基准 `{target_reg}`）",
        f"- **验证协议**：5-Fold Stratified **GroupKFold**（按 `run_uid` 严格分组，零跨楼层泄漏；删除 `f48_hp`/`end_gold` 等事后特征）",
        f"- **特征维度**：`{d}` 维（宏观 `{macro_n}` + 显式协同交叉 `{syn_n}` + 卡牌 `{len(meta['card_vocab'])}` + 遗物 `{len(meta['relic_vocab'])}` + 首领 `{len(meta['boss_vocab'])}` + 版本 `{len(regimes)}`）",
        f"- **最优融合权重**：`blend_lr_weight = {best_blend_w:.2f}`（LR `{best_blend_w*100:.0f}%` + MLP `{(1-best_blend_w)*100:.0f}%`）",
        f"- **基准胜率锚点**（`{target_reg}` 加权平均态）：`{p0*100:.1f}%` | IPS 裁剪上限：`{args.ips_clip}` | 训练耗时：`{time.time() - t0:.2f}s`",
        "",
        "## 1. 5-Fold GroupKFold 交叉验证结果",
        "",
        "| 模型 | 步级 OOF AUC | 步级 wLogLoss | 步级 wBrier | 局级均分 AUC | 最新批次 AUC | 最新批次 LL |",
        "| :--- | :---: | :---: | :---: | :---: | :---: | :---: |",
    ]
    for label, key in [
        ("Baseline（仅版本）", "baseline_regime_only"),
        (f"L2 逻辑回归 (λ={best_lam:g})", "logistic_l2"),
        ("残差 MLP（SiLU+Dropout）", "residual_mlp"),
        (f"融合集成 (LR={best_blend_w:.2f})", "blended_ensemble"),
    ]:
        m = metrics[key]
        lines.append(
            f"| {label} | `{m['step_auc']:.4f}` | `{m['step_logloss']:.4f}` | `{m['step_brier']:.4f}` | `{m['run_auc']:.4f}` | `{m['latest_auc']:.4f}` | `{m['latest_logloss']:.4f}` |"
        )

    lines += ["", "## 2. 校准度检查（融合集成，5 等频分箱）", "", "| 分箱 | 步数 | 预测均值 | 真实胜率 | 偏差 |", "| :---: | :---: | :---: | :---: | :---: |"]
    for bi, cnt, pm_val, ym_val in calib_rows:
        lines.append(f"| Q{bi} | {cnt} | `{pm_val*100:.1f}%` | `{ym_val*100:.1f}%` | `{(ym_val - pm_val)*100:+.1f}%` |")

    lines += ["", "## 3. 宏观与 8 维协同交叉特征权重（标准化后）", "", "| 特征 | 权重 | 独立局数 |", "| :--- | :---: | :---: |"]
    for i in range(scaled_n):
        lines.append(f"| `{feat_names[i]}` | `{float(w_full[i]):+.4f}` | {feat_run_counts[i]} |")

    lines += ["", "## 4. Top 15 正向边际胜率单卡（+1 张，受控共现）", "", "| 排名 | 卡牌 | ID | 独立局数 | 权重 | 边际 ΔP(胜) |", "| :---: | :--- | :--- | :---: | :---: | :---: |"]
    for idx, (dp, wv, fq, cid, cn) in enumerate(card_effects[:15], 1):
        lines.append(f"| {idx} | {cn} | `{cid}` | {fq} | `{wv:+.3f}` | **`{dp*100:+.2f}%`** |")

    lines += ["", "## 5. Bottom 15 负向边际胜率单卡（+1 张，受控共现）", "", "| 排名 | 卡牌 | ID | 独立局数 | 权重 | 边际 ΔP(胜) |", "| :---: | :--- | :--- | :---: | :---: | :---: |"]
    for idx, (dp, wv, fq, cid, cn) in enumerate(reversed(card_effects[-15:]), 1):
        lines.append(f"| {idx} | {cn} | `{cid}` | {fq} | `{wv:+.3f}` | **`{dp*100:+.2f}%`** |")

    lines += ["", "## 6. Top 12 正向边际遗物", "", "| 排名 | 遗物 | ID | 独立局数 | 权重 | 边际 ΔP(胜) |", "| :---: | :--- | :--- | :---: | :---: | :---: |"]
    for idx, (dp, wv, fq, rid, cn) in enumerate(relic_effects[:12], 1):
        lines.append(f"| {idx} | {cn} | `{rid}` | {fq} | `{wv:+.3f}` | **`{dp*100:+.2f}%`** |")

    lines += ["", "## 7. Bottom 12 负向边际遗物", "", "| 排名 | 遗物 | ID | 独立局数 | 权重 | 边际 ΔP(胜) |", "| :---: | :--- | :--- | :---: | :---: | :---: |"]
    for idx, (dp, wv, fq, rid, cn) in enumerate(reversed(relic_effects[-12:]), 1):
        lines.append(f"| {idx} | {cn} | `{rid}` | {fq} | `{wv:+.3f}` | **`{dp*100:+.2f}%`** |")

    out_report_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"Saved model:  {out_model_path} ({out_model_path.stat().st_size // 1024} KB)")
    print(f"Saved report: {out_report_path}")


if __name__ == "__main__":
    main()
