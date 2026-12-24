#!/usr/bin/env python3
r"""
Sts2Trainer ML Dataset Builder & Case-Based Retriever
Converts raw %APPDATA%\Sts2Trainer\runs\*.jsonl files into two ML-ready datasets:
  1. draft_samples.jsonl         - Draft contexts paired with short-horizon proxy targets
                                   (next-5-floor avg HP lost, floors survived after pick).
  2. replay_preference_pairs.jsonl - Counterfactual action traces from F9 combat replays
                                     (better vs worse sequencing on the exact same encounter).

Also supports immediate small-sample case retrieval (--similar-deck) before enough data
exists to train a PyTorch / LightGBM model. Zero external dependencies.
"""

from __future__ import annotations

import argparse
import json
import os
from collections import defaultdict
from pathlib import Path
from typing import Any


def default_base_dir() -> Path:
    appdata = os.environ.get("APPDATA")
    if appdata:
        return Path(appdata) / "Sts2Trainer"
    return Path.home() / ".config" / "Sts2Trainer"


def load_jsonl(path: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8-sig") as fh:
        for raw in fh:
            line = raw.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except json.JSONDecodeError:
                continue
    return rows


def extract_draft_samples(events: list[dict[str, Any]], run_name: str, horizon_floors: int = 5) -> list[dict[str, Any]]:
    run_starts = [e for e in events if e.get("event") == "run_start"]
    run_meta = run_starts[-1] if run_starts else {}
    character = run_meta.get("character", "Unknown")
    ascension = int(run_meta.get("ascension", 0))

    combats = [e for e in events if e.get("event") == "combat_end"]
    drafts = [e for e in events if e.get("event") == "draft_decision"]

    max_floor_reached = 0
    for e in events:
        fl = e.get("floor")
        if isinstance(fl, int) and fl > max_floor_reached:
            max_floor_reached = fl

    samples: list[dict[str, Any]] = []
    for d in drafts:
        floor = int(d.get("floor", 0))
        horizon_combats = [
            c for c in combats
            if floor < int(c.get("floor", 0)) <= floor + horizon_floors
        ]
        total_hp_lost = sum(int(c.get("hp_lost", 0)) for c in horizon_combats)
        avg_hp_lost = (total_hp_lost / len(horizon_combats)) if horizon_combats else None
        died_in_horizon = any(not bool(c.get("victory", True)) for c in horizon_combats)

        hp = int(d.get("hp", 0))
        max_hp = int(d.get("max_hp", 0))
        hp_ratio = round(hp / max_hp, 4) if max_hp > 0 else None

        samples.append({
            "run_file": run_name,
            "character": character,
            "ascension": ascension,
            "act_index": int(d.get("act_index", 0)),
            "act_boss_id": d.get("act_boss_id", "unknown_boss"),
            "floor": floor,
            "hp": hp,
            "max_hp": max_hp,
            "hp_ratio": hp_ratio,
            "gold": int(d.get("gold", 0)),
            "deck_size": int(d.get("deck_size", 0)),
            "deck_ids": d.get("deck_ids", []),
            "relic_ids": d.get("relic_ids", []),
            "potion_ids": d.get("potion_ids", []),
            "offered_ids": d.get("offered_ids", []),
            "offered": d.get("offered", []),
            "chosen_id": d.get("chosen_id", d.get("chosen", "")),
            "chosen": d.get("chosen", ""),
            "chosen_roles": d.get("chosen_roles", ""),
            "skipped": bool(d.get("skipped", False)),
            # Short-horizon proxy labels (lower hp_lost & higher floors_survived = better)
            "proxy_horizon_floors": horizon_floors,
            "proxy_next_combats": len(horizon_combats),
            "proxy_next_total_hp_lost": total_hp_lost,
            "proxy_next_avg_hp_lost": round(avg_hp_lost, 3) if avg_hp_lost is not None else None,
            "proxy_died_in_horizon": died_in_horizon,
            "proxy_floors_survived_after": max(0, max_floor_reached - floor),
        })

    return samples


def extract_replay_pairs(events: list[dict[str, Any]], run_name: str) -> list[dict[str, Any]]:
    steps_by_attempt: dict[tuple[str, int], list[dict[str, Any]]] = defaultdict(list)
    outcome_by_attempt: dict[tuple[str, int], dict[str, Any]] = {}

    for e in events:
        ev = e.get("event")
        gid = e.get("combat_group_id")
        if not gid:
            continue

        if ev == "action_step":
            aid = int(e.get("attempt_id", 1))
            steps_by_attempt[(gid, aid)].append({
                "round": int(e.get("round", 1)),
                "step": int(e.get("step_index", 0)),
                "card_id": e.get("card_id", ""),
                "card_roles": e.get("card_roles", ""),
                "target_id": e.get("target_id"),
                "player_hp": int(e.get("player_hp", 0)),
                "player_block": int(e.get("player_block", 0)),
                "energy_after": int(e.get("energy_after", 0)),
                "stars_after": int(e.get("stars_after", 0)),
                "incoming_damage_after": int(e.get("incoming_damage_after", 0)),
            })
        elif ev == "replay_triggered":
            aid = int(e.get("attempt_number", 1))
            outcome_by_attempt[(gid, aid)] = {
                "encounter": e.get("encounter", "unknown"),
                "floor": int(e.get("floor", 0)),
                "hp_lost": int(e.get("hp_lost_before_reload", 0)),
                "completed_victory": False,
                "ended_by": "F9_reload",
            }
        elif ev == "combat_end":
            aid = int(e.get("attempt_id", 1))
            outcome_by_attempt[(gid, aid)] = {
                "encounter": e.get("encounter", "unknown"),
                "floor": int(e.get("floor", 0)),
                "hp_lost": int(e.get("hp_lost", 0)),
                "completed_victory": bool(e.get("victory", False)),
                "ended_by": "combat_end",
            }

    attempts_by_group: dict[str, list[int]] = defaultdict(list)
    for (gid, aid) in sorted(outcome_by_attempt.keys()):
        attempts_by_group[gid].append(aid)

    pairs: list[dict[str, Any]] = []
    for gid, aids in attempts_by_group.items():
        if len(aids) < 2:
            continue
        for i in range(len(aids)):
            for j in range(i + 1, len(aids)):
                a1, a2 = aids[i], aids[j]
                o1, o2 = outcome_by_attempt[(gid, a1)], outcome_by_attempt[(gid, a2)]

                # Rank: completed victory > non-victory; then lower hp_lost wins.
                score1 = (1 if o1["completed_victory"] else 0, -o1["hp_lost"])
                score2 = (1 if o2["completed_victory"] else 0, -o2["hp_lost"])
                if score1 == score2:
                    continue

                if score1 > score2:
                    better_id, worse_id = a1, a2
                    better_out, worse_out = o1, o2
                else:
                    better_id, worse_id = a2, a1
                    better_out, worse_out = o2, o1

                pairs.append({
                    "run_file": run_name,
                    "combat_group_id": gid,
                    "encounter": better_out["encounter"],
                    "floor": better_out["floor"],
                    "hp_saved_delta": worse_out["hp_lost"] - better_out["hp_lost"],
                    "chosen_attempt": {
                        "attempt_id": better_id,
                        **better_out,
                        "action_trace": steps_by_attempt.get((gid, better_id), []),
                    },
                    "rejected_attempt": {
                        "attempt_id": worse_id,
                        **worse_out,
                        "action_trace": steps_by_attempt.get((gid, worse_id), []),
                    },
                })

    return pairs


def retrieve_similar_drafts(
    samples: list[dict[str, Any]],
    query_deck_ids: set[str],
    query_act: int | None,
    top_k: int,
) -> list[tuple[float, dict[str, Any]]]:
    scored: list[tuple[float, dict[str, Any]]] = []
    for s in samples:
        deck_set = set(s.get("deck_ids") or [])
        if not deck_set or not query_deck_ids:
            jaccard = 0.0
        else:
            jaccard = len(deck_set & query_deck_ids) / len(deck_set | query_deck_ids)

        act_bonus = 0.15 if (query_act is not None and s.get("act_index") == query_act) else 0.0
        score = jaccard + act_bonus
        scored.append((score, s))

    scored.sort(key=lambda item: item[0], reverse=True)
    return scored[:top_k]


def write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as fh:
        for row in rows:
            fh.write(json.dumps(row, ensure_ascii=False) + "\n")


def main() -> int:
    base = default_base_dir()
    parser = argparse.ArgumentParser(description="Build ML datasets & retrieve similar historical draft cases.")
    parser.add_argument("--runs-dir", type=Path, default=base / "runs", help="Directory containing run_*.jsonl files.")
    parser.add_argument("--out-dir", type=Path, default=base / "ml_datasets", help="Output directory for ML datasets.")
    parser.add_argument("--horizon", type=int, default=5, help="Forward floor horizon for draft proxy targets.")
    parser.add_argument("--similar-deck", type=str, default="", help="Comma-separated card IDs to query similar historical drafts.")
    parser.add_argument("--act", type=int, default=None, help="Optional 0-based act index bonus for similarity retrieval.")
    parser.add_argument("--top", type=int, default=3, help="Number of similar historical cases to display.")
    args = parser.parse_args()

    if not args.runs_dir.exists():
        print(f"[Sts2Trainer] Runs directory not found: {args.runs_dir}")
        return 1

    run_files = sorted(args.runs_dir.glob("*.jsonl"))
    all_drafts: list[dict[str, Any]] = []
    all_pairs: list[dict[str, Any]] = []

    for rf in run_files:
        events = load_jsonl(rf)
        all_drafts.extend(extract_draft_samples(events, rf.name, horizon_floors=args.horizon))
        all_pairs.extend(extract_replay_pairs(events, rf.name))

    draft_out = args.out_dir / "draft_samples.jsonl"
    pairs_out = args.out_dir / "replay_preference_pairs.jsonl"
    write_jsonl(draft_out, all_drafts)
    write_jsonl(pairs_out, all_pairs)

    print(f"[Sts2Trainer] Processed {len(run_files)} run file(s):")
    print(f"  - Draft samples: {len(all_drafts)} -> {draft_out}")
    print(f"  - F9 counterfactual preference pairs: {len(all_pairs)} -> {pairs_out}")

    if args.similar_deck.strip():
        q_ids = {x.strip() for x in args.similar_deck.split(",") if x.strip()}
        matches = retrieve_similar_drafts(all_drafts, q_ids, args.act, args.top)
        print(f"\n[Case-Based Retrieval] Top {len(matches)} similar draft situations:")
        for rank, (score, s) in enumerate(matches, start=1):
            avg_loss = s["proxy_next_avg_hp_lost"]
            loss_str = f"{avg_loss:.1f} HP/战" if avg_loss is not None else "暂无后续战斗"
            print(
                f"  #{rank} (sim={score:.2f}) {s['run_file']} Act{s['act_index']+1} F{s['floor']} | "
                f"选了: {s['chosen']} ({s['chosen_roles']}) | 后续{s['proxy_horizon_floors']}层场均掉血: {loss_str}, 多活 {s['proxy_floors_survived_after']} 层"
            )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
