#!/usr/bin/env python3
"""
Sts2Trainer Post-Run Review Analyzer (v2.0)
Reads a JSONL telemetry file exported by Sts2Trainer and generates a structured Markdown coaching report,
covering HP loss, energy economy, play-before-draw sequencing mistakes, status/buff coverage, and role-tagged drafts.
Zero external dependencies (Python 3 standard library only).
"""

from __future__ import annotations

import argparse
import json
import os
from collections import defaultdict
from pathlib import Path
from typing import Any


def default_runs_dir() -> Path:
    appdata = os.environ.get("APPDATA")
    if appdata:
        return Path(appdata) / "Sts2Trainer" / "runs"
    return Path.home() / ".config" / "Sts2Trainer" / "runs"


def find_latest_jsonl(runs_dir: Path) -> Path:
    if not runs_dir.exists():
        raise FileNotFoundError(f"Runs directory not found: {runs_dir}")
    files = sorted(runs_dir.glob("*.jsonl"), key=lambda p: p.stat().st_mtime, reverse=True)
    if not files:
        raise FileNotFoundError(f"No .jsonl run files found in: {runs_dir}")
    return files[0]


def load_events(path: Path) -> list[dict[str, Any]]:
    events: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8-sig") as fh:
        for line_no, raw in enumerate(fh, start=1):
            line = raw.strip()
            if not line:
                continue
            try:
                events.append(json.loads(line))
            except json.JSONDecodeError as exc:
                print(f"[warn] Skipping malformed JSON on line {line_no}: {exc}")
    return events


def build_report(events: list[dict[str, Any]], source_name: str) -> str:
    run_starts = [e for e in events if e.get("event") == "run_start"]
    drafts = [e for e in events if e.get("event") == "draft_decision"]
    turns = [e for e in events if e.get("event") == "turn_summary"]
    combats = [e for e in events if e.get("event") == "combat_end"]
    replays = [e for e in events if e.get("event") == "replay_triggered"]

    run_meta = run_starts[-1] if run_starts else {}
    character = run_meta.get("character", "Unknown")
    ascension = run_meta.get("ascension", 0)
    game_mode = run_meta.get("game_mode", "Standard")

    total_hp_lost = sum(int(c.get("hp_lost", 0)) for c in combats)
    total_wasted_energy = sum(int(t.get("energy_wasted", 0)) for t in turns)
    overblock_turns = [t for t in turns if int(t.get("overblock", 0)) >= 8 and int(t.get("incoming_damage", 0)) > 0]
    play_before_draw_turns = [t for t in turns if bool(t.get("play_before_draw", False))]
    status_or_buff_turns = [t for t in turns if bool(t.get("used_status_or_buff", False))]
    status_cov_pct = (len(status_or_buff_turns) / len(turns) * 100.0) if turns else 0.0

    skipped_drafts = sum(1 for d in drafts if d.get("skipped"))
    skip_rate = (skipped_drafts / len(drafts) * 100.0) if drafts else 0.0

    lines: list[str] = []
    lines.append(f"# 《杀戮尖塔2》对局复盘战报 ({source_name})")
    lines.append("")
    lines.append("## 1. 对局总览")
    lines.append("")
    lines.append("| 指标 | 数值 |")
    lines.append("| :--- | :--- |")
    lines.append(f"| 角色 / 模式 | {character} / {game_mode} (A{ascension}) |")
    lines.append(f"| 记录战斗场次 | {len(combats)} 场 |")
    lines.append(f"| 累计战损 | -{total_hp_lost} HP |")
    lines.append(f"| 选牌次数 / 跳过率 | {len(drafts)} 次 / {skip_rate:.1f}% ({skipped_drafts} 次跳过) |")
    lines.append(f"| 累计浪费能量 | {total_wasted_energy} 点 (共 {len(turns)} 回合) |")
    lines.append(f"| 疑似“先打后抽”牌序回合 | {len(play_before_draw_turns)} 回合 |")
    lines.append(f"| 负面状态 / 增益覆盖回合 | {len(status_or_buff_turns)} / {len(turns)} ({status_cov_pct:.1f}%) |")
    lines.append(f"| 明显过度防御回合 (溢出>=8) | {len(overblock_turns)} 回合 |")
    lines.append(f"| 沙盒重演练习次数 (F9) | {len(replays)} 次 |")
    lines.append("")

    turns_by_combat: dict[tuple[int, str], list[dict[str, Any]]] = defaultdict(list)
    for t in turns:
        key = (int(t.get("floor", 0)), str(t.get("encounter", "unknown")))
        turns_by_combat[key].append(t)

    lines.append("## 2. 战损 Top 3 战斗复盘")
    lines.append("")
    if not combats:
        lines.append("_本局暂无完整战斗结束记录。_")
        lines.append("")
    else:
        worst_combats = sorted(combats, key=lambda c: int(c.get("hp_lost", 0)), reverse=True)[:3]
        for rank, c in enumerate(worst_combats, start=1):
            floor = int(c.get("floor", 0))
            enc = str(c.get("encounter", "unknown"))
            hp_lost = int(c.get("hp_lost", 0))
            rounds = int(c.get("rounds", 0))
            victory = "胜" if c.get("victory") else "负"
            lines.append(f"### #{rank} F{floor} — {enc} (掉血 -{hp_lost} HP, {rounds} 回合, {victory})")
            lines.append("")
            c_turns = turns_by_combat.get((floor, enc), [])
            if not c_turns:
                lines.append("_无逐回合牌序记录。_")
                lines.append("")
                continue
            lines.append("| 回合 | 起手牌 | 出牌顺序 | 浪费能量 | 来袭/格挡(溢出) | 回合掉血 | 牌序标记 |")
            lines.append("| :--- | :--- | :--- | :--- | :--- | :--- | :--- |")
            for t in c_turns:
                hand = ", ".join(t.get("starting_hand", [])) or "-"
                played = " -> ".join(t.get("cards_played", [])) or "(未出牌)"
                wasted = int(t.get("energy_wasted", 0))
                inc = int(t.get("incoming_damage", 0))
                blk = int(t.get("block_end", 0))
                ovb = int(t.get("overblock", 0))
                t_lost = int(t.get("hp_lost", 0))
                flags: list[str] = []
                if t.get("play_before_draw"):
                    flags.append("先打后抽")
                if t.get("used_status_or_buff"):
                    flags.append("含状态/增益")
                flag_text = ", ".join(flags) if flags else "-"
                lines.append(f"| R{t.get('round', '?')} | {hand} | {played} | {wasted} | {inc}/{blk} (+{ovb}) | -{t_lost} | {flag_text} |")
            lines.append("")

    lines.append("## 3. 抓卡时间线复盘（含职能标签）")
    lines.append("")
    if not drafts:
        lines.append("_本局暂无选牌记录。_")
    else:
        lines.append("| 楼层 | 当时牌库 | 候选卡牌（附自动识别职能） | 你的选择 |")
        lines.append("| :--- | :--- | :--- | :--- |")
        for d in drafts:
            offered = " / ".join(d.get("offered", []))
            if d.get("skipped"):
                chosen = "**跳过**"
            else:
                roles = d.get("chosen_roles")
                chosen = f"**{d.get('chosen', '')}**" + (f" [{roles}]" if roles else "")
            lines.append(f"| F{d.get('floor', 0)} | {d.get('deck_size', 0)} 张 | {offered} | {chosen} |")
    lines.append("")

    lines.append("## 4. 实战习惯与短板提示")
    lines.append("")
    findings: list[str] = []
    if len(play_before_draw_turns) >= 2:
        findings.append(
            f"- 检测到 **{len(play_before_draw_turns)} 个回合**出现“先打非过牌、再打过牌”的牌序，建议复盘是否过早锁定费用导致漏看抽上来的更优解。"
        )
    if turns and status_cov_pct < 20.0 and total_hp_lost >= 25:
        findings.append(
            f"- 负面状态/增益回合覆盖率仅 **{status_cov_pct:.1f}%** 且战损偏高 (-{total_hp_lost} HP)，建议评估卡组是否缺乏易伤、虚弱或长线成长手段。"
        )
    if total_wasted_energy >= 5:
        findings.append(f"- 本局累计浪费 **{total_wasted_energy} 点能量**，建议重点复盘上述高战损战斗中是否存在过牌不足或费用曲线过高的问题。")
    if len(overblock_turns) >= 3:
        findings.append(f"- 有 **{len(overblock_turns)} 个回合**格挡溢出 >= 8，说明可能存在防守过剩、错失抢血/击杀节奏的倾向。")
    if drafts and skip_rate < 15.0:
        findings.append(f"- 选牌跳过率仅 **{skip_rate:.1f}%**，注意区分“自带过牌/消耗的功能卡”与“纯占位膨胀卡”，避免稀释核心运转。")
    if not findings:
        findings.append("- 牌序信息利用、能量效率、状态覆盖与抓卡节奏整体健康，无明显统计异常。")
    lines.extend(findings)
    lines.append("")

    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description="Analyze Sts2Trainer JSONL telemetry into a Markdown review report.")
    parser.add_argument("--input", "-i", type=Path, help="Path to a specific .jsonl run file (defaults to latest run).")
    parser.add_argument("--output", "-o", type=Path, help="Output Markdown path (defaults to <input>.md).")
    args = parser.parse_args()

    input_path: Path = args.input if args.input else find_latest_jsonl(default_runs_dir())
    events = load_events(input_path)
    report = build_report(events, input_path.name)

    output_path: Path = args.output if args.output else input_path.with_suffix(".md")
    output_path.write_text(report, encoding="utf-8")
    print(f"[Sts2Trainer] Review report written to: {output_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
