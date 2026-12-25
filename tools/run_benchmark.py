#!/usr/bin/env python3
"""
Headless Seeded Benchmark Runner for Sts2Trainer (Option B: Real Engine + Zero Cheats).

Runs real Slay the Spire 2 full runs via:
  SlayTheSpire2.exe --headless --force-steam=off
with STS2TRAINER_BENCH_* environment variables so Sts2Trainer's BenchmarkHooks take over
Mega Crit's AutoSlayer, strip all cheat buffs, and play every combat/draft/map/event/rest/shop
decision strictly with Sts2Trainer.Core's local C# algorithms (NO external LLM calls).

Safety guarantees:
1. Uses --force-steam=off so the user's Steam Cloud saves (%APPDATA%\\SlayTheSpire2\\steam) are NEVER touched.
2. Backs up %APPDATA%\\SlayTheSpire2\\default before running and restores it unconditionally in finally{}.
3. Kills any hung child process cleanly after --timeout seconds.
"""

import argparse
import collections
import datetime
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

DEFAULT_GAME_EXE = r"D:\Steam\steamapps\common\Slay the Spire 2\SlayTheSpire2.exe"


def backup_default_profile(appdata_sts2: Path) -> Path | None:
    default_dir = appdata_sts2 / "default"
    if not default_dir.exists():
        return None
    backup_root = Path(tempfile.mkdtemp(prefix="sts2_default_backup_"))
    backup_copy = backup_root / "default"
    shutil.copytree(default_dir, backup_copy)
    return backup_root


def restore_default_profile(appdata_sts2: Path, backup_root: Path | None) -> None:
    default_dir = appdata_sts2 / "default"
    try:
        if default_dir.exists():
            shutil.rmtree(default_dir, ignore_errors=True)
        if backup_root is not None:
            backup_copy = backup_root / "default"
            if backup_copy.exists():
                shutil.copytree(backup_copy, default_dir)
            shutil.rmtree(backup_root, ignore_errors=True)
    except Exception as exc:
        print(f"[WARN] Failed restoring default save profile: {exc}", file=sys.stderr)


def prepare_benchmark_default_settings(appdata_sts2: Path) -> None:
    """
    Configure default/1/settings.save so headless runs:
    - skip EA disclaimer and intro logo
    - enable mods with ONLY local Sts2Trainer loaded (no third-party Workshop mods interfering)
    """
    settings_path = appdata_sts2 / "default" / "1" / "settings.save"
    settings_path.parent.mkdir(parents=True, exist_ok=True)
    data = {}
    if settings_path.exists():
        try:
            data = json.loads(settings_path.read_text(encoding="utf-8"))
        except Exception:
            data = {}
    data["language"] = data.get("language", "zhs")
    data["seen_ea_disclaimer"] = True
    data["skip_intro_logo"] = True
    data["schema_version"] = data.get("schema_version", 8)
    data["mod_settings"] = {
        "mods_enabled": True,
        "mod_list": [
            {
                "id": "Sts2Trainer",
                "is_enabled": True,
                "source": "mods_directory",
            }
        ],
    }
    settings_path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")


def run_single_seed(
    game_exe: Path,
    seed: str,
    character: str,
    out_jsonl: Path,
    log_dir: Path,
    timeout_sec: int,
    time_scale: float,
    max_turns: int,
) -> dict:
    run_log = log_dir / f"seed_{seed}_{character}.log"
    stdout_log = log_dir / f"seed_{seed}_{character}_stdout.log"

    # Count existing lines in out_jsonl so we can detect the exact line written by this run
    prev_lines = 0
    if out_jsonl.exists():
        prev_lines = sum(1 for _ in out_jsonl.open("r", encoding="utf-8"))

    env = os.environ.copy()
    env["STS2TRAINER_BENCH_SEED"] = seed
    env["STS2TRAINER_BENCH_CHAR"] = character
    env["STS2TRAINER_BENCH_OUT"] = str(out_jsonl)
    env["STS2TRAINER_BENCH_LOG"] = str(run_log)
    env["STS2TRAINER_BENCH_TIMESCALE"] = str(time_scale)
    env["STS2TRAINER_BENCH_MAX_TURNS"] = str(max_turns)

    cmd = [
        str(game_exe),
        "--headless",
        "--force-steam=off",
        "--autoslay",
        f"--seed={seed}",
        f"--log-file={run_log}",
    ]

    t0 = time.time()
    timed_out = False
    return_code = -1

    with stdout_log.open("w", encoding="utf-8", errors="replace") as f_out:
        proc = subprocess.Popen(
            cmd,
            cwd=str(game_exe.parent),
            env=env,
            stdout=f_out,
            stderr=subprocess.STDOUT,
        )
        try:
            return_code = proc.wait(timeout=timeout_sec)
        except subprocess.TimeoutExpired:
            timed_out = True
            proc.kill()
            proc.wait(timeout=10)

    elapsed = round(time.time() - t0, 2)

    # Read new JSONL record if mod wrote one
    new_record = None
    if out_jsonl.exists():
        lines = [ln.strip() for ln in out_jsonl.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if len(lines) > prev_lines:
            try:
                new_record = json.loads(lines[-1])
            except json.JSONDecodeError:
                new_record = None

    if new_record is None:
        new_record = {
            "seed": seed,
            "character": character,
            "victory": False,
            "outcome": "timeout" if timed_out else "crash_or_no_result",
            "act_reached": 0,
            "floor_reached": 0,
            "combats_entered": 0,
            "combats_won": 0,
            "total_hp_lost": 0,
            "potions_used": 0,
            "cards_played": 0,
            "final_hp": 0,
            "max_hp": 0,
            "gold": 0,
            "deck_size": 0,
            "relics_count": 0,
            "killer_encounter_id": "",
            "killer_encounter_title": "",
            "killer_room_type": "",
            "duration_sec": elapsed,
            "error": f"timeout={timed_out}, exit_code={return_code}",
        }
        with out_jsonl.open("a", encoding="utf-8") as f:
            f.write(json.dumps(new_record, ensure_ascii=False) + "\n")

    new_record["wall_sec"] = elapsed
    new_record["exit_code"] = return_code
    return new_record


def print_summary(results: list[dict], out_jsonl: Path) -> None:
    total = len(results)
    if total == 0:
        print("No benchmark runs completed.")
        return

    wins = sum(1 for r in results if r.get("victory"))
    defeats = sum(1 for r in results if r.get("outcome") == "defeat")
    errors = total - wins - defeats
    act2_plus = sum(1 for r in results if r.get("act_reached", 0) >= 2)
    act3_plus = sum(1 for r in results if r.get("act_reached", 0) >= 3)
    avg_floor = sum(r.get("floor_reached", 0) for r in results) / total
    avg_combats = sum(r.get("combats_won", 0) for r in results) / total
    avg_hp_lost = sum(r.get("total_hp_lost", 0) for r in results) / total
    avg_wall = sum(r.get("wall_sec", r.get("duration_sec", 0)) for r in results) / total

    print("\n================ Sts2Trainer Headless Seeded Benchmark Summary ================")
    print(f"Runs: {total} | Wins: {wins} ({wins/total*100:.1f}%) | Defeats: {defeats} | Errors/Timeouts: {errors}")
    print(f"Reached Act 2+: {act2_plus}/{total} ({act2_plus/total*100:.1f}%) | Reached Act 3+: {act3_plus}/{total} ({act3_plus/total*100:.1f}%)")
    print(f"Avg Floor: {avg_floor:.1f} | Avg Combats Won: {avg_combats:.1f} | Avg Combat HP Lost: {avg_hp_lost:.1f} | Avg Wall Time: {avg_wall:.1f}s")
    print("-------------------------------------------------------------------------------")
    print(f"{'Seed':<10} {'Char':<11} {'Outcome':<10} {'Act':<4} {'Flr':<4} {'WinC':<5} {'HP-':<5} {'Pot':<4} {'Time':<6} {'Killer'}")
    for r in results:
        killer = r.get("killer_encounter_title") or r.get("killer_encounter_id") or r.get("error") or "-"
        print(
            f"{str(r.get('seed')):<10} "
            f"{str(r.get('character')):<11} "
            f"{str(r.get('outcome')):<10} "
            f"{int(r.get('act_reached', 0)):<4} "
            f"{int(r.get('floor_reached', 0)):<4} "
            f"{int(r.get('combats_won', 0)):<5} "
            f"{int(r.get('total_hp_lost', 0)):<5} "
            f"{int(r.get('potions_used', 0)):<4} "
            f"{r.get('wall_sec', r.get('duration_sec', 0)):<6.1f} "
            f"{killer}"
        )

    killers = collections.Counter(
        f"{r.get('killer_encounter_title') or r.get('killer_encounter_id')} ({r.get('killer_room_type')}, Act {r.get('act_reached')})"
        for r in results
        if not r.get("victory") and (r.get("killer_encounter_id") or r.get("killer_encounter_title"))
    )
    if killers:
        print("-------------------------------------------------------------------------------")
        print("Top Killer Encounters:")
        for name, cnt in killers.most_common(8):
            print(f"  - {name}: {cnt}")
    print(f"JSONL Output: {out_jsonl}")
    print("===============================================================================\n")


def main() -> int:
    parser = argparse.ArgumentParser(description="Run real headless seeded Sts2Trainer benchmarks (zero cheats).")
    parser.add_argument("--game-exe", default=DEFAULT_GAME_EXE, help="Path to SlayTheSpire2.exe")
    parser.add_argument("--character", default="IRONCLAD", help="Character ID (IRONCLAD, SILENT, DEFECT, NECROBINDER, REGENT)")
    parser.add_argument("--seeds", nargs="*", help="Explicit seed list (e.g. --seeds BENCH1 BENCH2 BENCH3)")
    parser.add_argument("--count", type=int, default=5, help="Number of sequential seeds if --seeds not provided")
    parser.add_argument("--seed-prefix", default="STS2BENCH", help="Prefix for generated seeds")
    parser.add_argument("--start-index", type=int, default=1, help="Start index for generated seeds")
    parser.add_argument("--timeout", type=int, default=240, help="Per-seed wall-clock timeout in seconds")
    parser.add_argument("--timescale", type=float, default=4.0, help="Godot Engine.TimeScale multiplier")
    parser.add_argument("--max-turns", type=int, default=60, help="Max turns per combat before aborting")
    parser.add_argument("--out-dir", default="benchmark_runs", help="Directory for logs and JSONL results")
    args = parser.parse_args()

    game_exe = Path(args.game_exe)
    if not game_exe.exists():
        print(f"[ERROR] Game executable not found: {game_exe}", file=sys.stderr)
        return 2

    seeds = args.seeds if args.seeds else [f"{args.seed_prefix}{i}" for i in range(args.start_index, args.start_index + args.count)]

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    run_dir = Path(args.out_dir).resolve() / f"{ts}_{args.character.lower()}"
    run_dir.mkdir(parents=True, exist_ok=True)
    out_jsonl = run_dir / "results.jsonl"

    appdata_sts2 = Path(os.environ.get("APPDATA", "")) / "SlayTheSpire2"
    backup_root = backup_default_profile(appdata_sts2) if appdata_sts2.exists() else None
    if appdata_sts2.exists():
        prepare_benchmark_default_settings(appdata_sts2)
    print(f"[Bench] Steam saves untouched (--force-steam=off). Backed up default profile: {backup_root is not None}")
    print(f"[Bench] Running {len(seeds)} seed(s) for {args.character} -> {run_dir}")

    results: list[dict] = []
    try:
        for idx, seed in enumerate(seeds, 1):
            print(f"[{idx}/{len(seeds)}] Launching headless seed={seed} char={args.character} ...", flush=True)
            rec = run_single_seed(
                game_exe=game_exe,
                seed=seed,
                character=args.character.upper(),
                out_jsonl=out_jsonl,
                log_dir=run_dir,
                timeout_sec=args.timeout,
                time_scale=args.timescale,
                max_turns=args.max_turns,
            )
            results.append(rec)
            status = "WIN" if rec.get("victory") else rec.get("outcome", "?")
            print(
                f"    -> {status} | Act {rec.get('act_reached')} Floor {rec.get('floor_reached')} | "
                f"CombatsWon={rec.get('combats_won')} HP-={rec.get('total_hp_lost')} | "
                f"Killer={rec.get('killer_encounter_title') or rec.get('killer_encounter_id') or '-'} ({rec.get('wall_sec')}s)",
                flush=True,
            )
    finally:
        if appdata_sts2.exists():
            restore_default_profile(appdata_sts2, backup_root)
            print("[Bench] Restored default profile cleanly.")

    print_summary(results, out_jsonl)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
