#!/usr/bin/env python3
"""
Headless Seeded Benchmark Runner for Sts2Trainer (Option B: Real Engine + Zero Cheats + N-Way Parallel).

Runs real Slay the Spire 2 full runs via:
  SlayTheSpire2.exe --headless --force-steam=off
with STS2TRAINER_BENCH_* environment variables so Sts2Trainer's BenchmarkHooks take over
Mega Crit's AutoSlayer, strip all cheat buffs, and play every combat/draft/map/event/rest/shop
decision strictly with Sts2Trainer.Core's local C# algorithms (NO external LLM calls).

Multi-Worker Parallel Isolation (--workers N):
- Each concurrent worker slot (1..N) receives a unique --clientId={worker_uid} (9001..9000+N),
  which NullPlatformUtilStrategy parses before SaveManager binds _saveStore, redirecting saves/prefs/progress
  into its own isolated %APPDATA%\\SlayTheSpire2\\default\\900{i}\\ directory, with per-seed output files.
- Stale current_run.save and *.tmp files in that worker's save directories are removed before each launch.
- Steam Cloud saves (%APPDATA%\\SlayTheSpire2\\steam) are NEVER touched, and %APPDATA%\\SlayTheSpire2\\default
  is backed up and restored unconditionally in finally{}.
"""

import argparse
import collections
import concurrent.futures
import datetime
import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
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


def write_isolated_settings(settings_path: Path, template_data: dict) -> None:
    settings_path.parent.mkdir(parents=True, exist_ok=True)
    data = dict(template_data)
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


def prepare_benchmark_worker_profiles(appdata_sts2: Path, workers: int) -> list[int]:
    """
    Configure default/1/settings.save (read-only bootstrap before mod init) AND
    isolated per-worker directories default/9001..default/{9000+workers} so N parallel
    SlayTheSpire2.exe instances never contend on current_run.save / progress.save / prefs.save.
    """
    base_settings = appdata_sts2 / "default" / "1" / "settings.save"
    template = {}
    if base_settings.exists():
        try:
            template = json.loads(base_settings.read_text(encoding="utf-8"))
        except Exception:
            template = {}

    write_isolated_settings(base_settings, template)

    worker_uids: list[int] = []
    for slot in range(1, max(1, workers) + 1):
        uid = 9000 + slot
        worker_dir = appdata_sts2 / "default" / str(uid)
        if worker_dir.exists():
            shutil.rmtree(worker_dir, ignore_errors=True)
        write_isolated_settings(worker_dir / "settings.save", template)
        worker_uids.append(uid)
    return worker_uids


def clean_worker_run_saves(appdata_sts2: Path | None, worker_uid: int) -> None:
    if appdata_sts2 is None:
        return
    worker_root = appdata_sts2 / "default" / str(worker_uid)
    for rel in ("modded/profile1/saves", "profile1/saves"):
        saves_dir = worker_root / rel
        if not saves_dir.exists():
            continue
        for name in ("current_run.save", "current_run.save.backup", "current_run_mp.save"):
            target = saves_dir / name
            if target.exists():
                try:
                    target.unlink()
                except OSError:
                    pass
        for tmp in saves_dir.glob("*.tmp"):
            try:
                tmp.unlink()
            except OSError:
                pass


def _safe_unlink(path: Path, retries: int = 6, delay: float = 0.25) -> None:
    for attempt in range(retries):
        try:
            if path.exists():
                path.unlink()
            return
        except (PermissionError, OSError):
            if attempt + 1 < retries:
                time.sleep(delay)


def run_single_seed(
    idx: int,
    game_exe: Path,
    seed: str,
    character: str,
    ascension: int,
    no_neow: bool,
    worker_uid: int,
    log_dir: Path,
    timeout_sec: int,
    time_scale: float,
    max_turns: int,
    appdata_sts2: Path | None = None,
    clairvoyant: bool = False,
    no_combat_sl: bool = False,
    keep_stdout_logs: bool = False,
    explore_eps: float = 0.0,
    explore_temp: float = 12.0,
    ml_model: str | None = None,
    ml_alpha: float | None = None,
) -> dict:
    clean_worker_run_saves(appdata_sts2, worker_uid)
    run_log = log_dir / f"seed_{seed}_{character}_A{ascension}.log"
    stdout_log = log_dir / f"seed_{seed}_{character}_A{ascension}_stdout.log"
    audit_jsonl = log_dir / f"seed_{seed}_{character}_A{ascension}_audit.jsonl"
    seed_out_jsonl = log_dir / f"_part_{idx:03d}_{seed}.jsonl"
    if seed_out_jsonl.exists():
        seed_out_jsonl.unlink()
    if audit_jsonl.exists():
        audit_jsonl.unlink()

    env = os.environ.copy()
    env["STS2TRAINER_BENCH_SEED"] = seed
    env["STS2TRAINER_BENCH_CHAR"] = character
    env["STS2TRAINER_BENCH_ASCENSION"] = str(ascension)
    env["STS2TRAINER_BENCH_WORKER_UID"] = str(worker_uid)
    env["STS2TRAINER_BENCH_NO_NEOW"] = "1" if no_neow else "0"
    env["STS2TRAINER_BENCH_CLAIRVOYANT"] = "1" if clairvoyant else "0"
    if no_combat_sl:
        env["STS2TRAINER_BENCH_COMBAT_SL"] = "0"
    if explore_eps > 0:
        env["STS2TRAINER_BENCH_EXPLORE_EPS"] = str(explore_eps)
        env["STS2TRAINER_BENCH_EXPLORE_TEMP"] = str(explore_temp)
    if ml_model is not None:
        env["STS2TRAINER_ML_MODEL"] = str(ml_model)
    if ml_alpha is not None:
        env["STS2TRAINER_ML_ALPHA"] = str(ml_alpha)
    env["STS2TRAINER_BENCH_OUT"] = str(seed_out_jsonl)
    env["STS2TRAINER_BENCH_AUDIT"] = str(audit_jsonl)
    env["STS2TRAINER_BENCH_LOG"] = str(run_log)
    env["STS2TRAINER_BENCH_TIMESCALE"] = str(time_scale)
    env["STS2TRAINER_BENCH_MAX_TURNS"] = str(max_turns)

    cmd = [
        str(game_exe),
        "--headless",
        "--force-steam=off",
        f"--clientId={worker_uid}",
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

    new_record = None
    if seed_out_jsonl.exists():
        lines = [ln.strip() for ln in seed_out_jsonl.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if lines:
            try:
                new_record = json.loads(lines[-1])
            except json.JSONDecodeError:
                new_record = None
        try:
            seed_out_jsonl.unlink()
        except OSError:
            pass

    if new_record is None:
        new_record = {
            "seed": seed,
            "character": character,
            "ascension": ascension,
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

    new_record["wall_sec"] = elapsed
    new_record["exit_code"] = return_code
    new_record["worker_uid"] = worker_uid

    is_normal_finish = (
        not timed_out
        and (bool(new_record.get("victory")) or new_record.get("outcome") == "defeat")
    )
    if is_normal_finish and not keep_stdout_logs:
        _safe_unlink(stdout_log)

    return new_record


def print_summary(results: list[dict], out_jsonl: Path, batch_wall_sec: float, workers: int) -> None:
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
    print(f"Runs: {total} (Workers={workers}) | Wins: {wins} ({wins/total*100:.1f}%) | Defeats: {defeats} | Errors/Timeouts: {errors}")
    print(f"Reached Act 2+: {act2_plus}/{total} ({act2_plus/total*100:.1f}%) | Reached Act 3+: {act3_plus}/{total} ({act3_plus/total*100:.1f}%)")
    print(f"Avg Floor: {avg_floor:.1f} | Avg Combats Won: {avg_combats:.1f} | Avg Combat HP Lost: {avg_hp_lost:.1f}")
    print(f"Avg Per-Seed Time: {avg_wall:.1f}s | Total Batch Wall Time: {batch_wall_sec:.1f}s")
    print("-------------------------------------------------------------------------------")
    print(f"{'Seed':<11} {'Char':<10} {'Asc':<4} {'Outcome':<9} {'Act':<4} {'Flr':<4} {'WinC':<5} {'HP-':<5} {'Pot':<4} {'Time':<6} {'Killer'}")
    for r in results:
        killer = r.get("killer_encounter_title") or r.get("killer_encounter_id") or r.get("error") or "-"
        print(
            f"{str(r.get('seed')):<11} "
            f"{str(r.get('character')):<10} "
            f"{int(r.get('ascension', 0)):<4} "
            f"{str(r.get('outcome')):<9} "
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
    parser = argparse.ArgumentParser(description="Run real headless seeded Sts2Trainer benchmarks (zero cheats, N-way parallel).")
    parser.add_argument("--game-exe", default=DEFAULT_GAME_EXE, help="Path to SlayTheSpire2.exe")
    parser.add_argument("--character", default="IRONCLAD", help="Character ID (IRONCLAD, SILENT, DEFECT, NECROBINDER, REGENT)")
    parser.add_argument("--ascension", type=int, default=0, help="Ascension level (0..15)")
    parser.add_argument("--workers", type=int, default=5, help="Number of parallel headless game workers (default: 5)")
    parser.add_argument("--no-neow", action="store_true", help="Do not reveal NeowEpoch (simulate first tutorial run)")
    parser.add_argument("--clairvoyant", action="store_true", help="Enable Clairvoyant lookahead mode (STS2TRAINER_BENCH_CLAIRVOYANT=1)")
    parser.add_argument("--no-combat-sl", action="store_true", help="Disable automatic combat S/L retry even when --clairvoyant is enabled")
    parser.add_argument("--keep-stdout-logs", action="store_true", help="Keep *_stdout.log files even for normal win/defeat runs (default: delete on normal finish, keep on error/crash/timeout)")
    parser.add_argument("--explore-eps", type=float, default=0.0, help="Off-policy Softmax-mixture exploration epsilon for overworld decisions (0.0=greedy, 0.15=recommended for ML data)")
    parser.add_argument("--explore-temp", type=float, default=12.0, help="Softmax temperature for off-policy exploration (default: 12.0)")
    parser.add_argument("--ml-model", default=None, help="Path to overworld_value_*.json model artifact, or NONE to disable (sets STS2TRAINER_ML_MODEL)")
    parser.add_argument("--ml-alpha", type=float, default=None, help="Residual scaling coefficient alpha (sets STS2TRAINER_ML_ALPHA)")
    parser.add_argument("--seeds", nargs="*", help="Explicit seed list (e.g. --seeds BENCH1 BENCH2 BENCH3)")
    parser.add_argument("--count", type=int, default=5, help="Number of sequential seeds if --seeds not provided")
    parser.add_argument("--seed-prefix", default="STS2BENCH", help="Prefix for generated seeds")
    parser.add_argument("--start-index", type=int, default=1, help="Start index for generated seeds")
    parser.add_argument("--timeout", type=int, default=260, help="Per-seed wall-clock timeout in seconds")
    parser.add_argument("--timescale", type=float, default=4.0, help="Godot Engine.TimeScale multiplier")
    parser.add_argument("--max-turns", type=int, default=60, help="Max turns per combat before aborting")
    parser.add_argument("--out-dir", default="benchmark_runs", help="Directory for logs and JSONL results")
    args = parser.parse_args()

    game_exe = Path(args.game_exe)
    if not game_exe.exists():
        print(f"[ERROR] Game executable not found: {game_exe}", file=sys.stderr)
        return 2

    seeds = args.seeds if args.seeds else [f"{args.seed_prefix}{i}" for i in range(args.start_index, args.start_index + args.count)]
    workers = max(1, min(args.workers, len(seeds)))

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    run_dir = Path(args.out_dir).resolve() / f"{ts}_{args.character.lower()}_a{args.ascension}"
    run_dir.mkdir(parents=True, exist_ok=True)
    out_jsonl = run_dir / "results.jsonl"

    appdata_sts2 = Path(os.environ.get("APPDATA", "")) / "SlayTheSpire2"
    backup_root = backup_default_profile(appdata_sts2) if appdata_sts2.exists() else None
    worker_uids = prepare_benchmark_worker_profiles(appdata_sts2, workers) if appdata_sts2.exists() else [9001 + i for i in range(workers)]

    uid_pool: queue.Queue[int] = queue.Queue()
    for uid in worker_uids:
        uid_pool.put(uid)

    print(f"[Bench] Steam saves untouched (--force-steam=off). Backed up default profile: {backup_root is not None}")
    print(f"[Bench] Running {len(seeds)} seed(s) with {workers} parallel worker(s) for {args.character} (A{args.ascension}) -> {run_dir}", flush=True)

    print_lock = threading.Lock()
    ordered_results: list[dict | None] = [None] * len(seeds)
    completed_count = 0
    batch_t0 = time.time()

    def worker_task(idx: int, seed: str) -> tuple[int, dict]:
        nonlocal completed_count
        uid = uid_pool.get()
        try:
            with print_lock:
                print(f"[START {idx+1}/{len(seeds)}] seed={seed} char={args.character} A{args.ascension} (worker={uid})", flush=True)
            rec = run_single_seed(
                idx=idx,
                game_exe=game_exe,
                seed=seed,
                character=args.character.upper(),
                ascension=args.ascension,
                no_neow=args.no_neow,
                worker_uid=uid,
                log_dir=run_dir,
                timeout_sec=args.timeout,
                time_scale=args.timescale,
                max_turns=args.max_turns,
                appdata_sts2=appdata_sts2 if appdata_sts2.exists() else None,
                clairvoyant=args.clairvoyant,
                no_combat_sl=args.no_combat_sl,
                keep_stdout_logs=args.keep_stdout_logs,
                explore_eps=args.explore_eps,
                explore_temp=args.explore_temp,
                ml_model=args.ml_model,
                ml_alpha=args.ml_alpha,
            )
            if (
                rec.get("outcome") == "crash_or_no_result"
                and rec.get("floor_reached", 0) == 0
                and rec.get("wall_sec", 999) < 20.0
            ):
                with print_lock:
                    print(f"[RETRY {idx+1}/{len(seeds)}] seed={seed} transient startup crash ({rec.get('wall_sec')}s), retrying once...", flush=True)
                time.sleep(1.5)
                rec = run_single_seed(
                    idx=idx,
                    game_exe=game_exe,
                    seed=seed,
                    character=args.character.upper(),
                    ascension=args.ascension,
                    no_neow=args.no_neow,
                    worker_uid=uid,
                    log_dir=run_dir,
                    timeout_sec=args.timeout,
                    time_scale=args.timescale,
                    max_turns=args.max_turns,
                    appdata_sts2=appdata_sts2 if appdata_sts2.exists() else None,
                    clairvoyant=args.clairvoyant,
                    no_combat_sl=args.no_combat_sl,
                    keep_stdout_logs=args.keep_stdout_logs,
                    explore_eps=args.explore_eps,
                    explore_temp=args.explore_temp,
                    ml_model=args.ml_model,
                    ml_alpha=args.ml_alpha,
                )
            with print_lock:
                completed_count += 1
                status = "WIN" if rec.get("victory") else rec.get("outcome", "?")
                print(
                    f"[DONE  {completed_count}/{len(seeds)}] seed={seed} -> {status} | "
                    f"Act {rec.get('act_reached')} Floor {rec.get('floor_reached')} | "
                    f"CombatsWon={rec.get('combats_won')} HP-={rec.get('total_hp_lost')} | "
                    f"Killer={rec.get('killer_encounter_title') or rec.get('killer_encounter_id') or '-'} ({rec.get('wall_sec')}s)",
                    flush=True,
                )
            return idx, rec
        finally:
            uid_pool.put(uid)

    try:
        with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as pool:
            futures = [pool.submit(worker_task, i, s) for i, s in enumerate(seeds)]
            with out_jsonl.open("a", encoding="utf-8") as f_stream:
                for fut in concurrent.futures.as_completed(futures):
                    idx, rec = fut.result()
                    ordered_results[idx] = rec
                    f_stream.write(json.dumps(rec, ensure_ascii=False) + "\n")
                    f_stream.flush()

        final_results = [r for r in ordered_results if r is not None]
        if not args.keep_stdout_logs:
            for r in final_results:
                if bool(r.get("victory")) or r.get("outcome") == "defeat":
                    cand_stdout = run_dir / f"seed_{r.get('seed')}_{r.get('character')}_A{r.get('ascension')}_stdout.log"
                    _safe_unlink(cand_stdout)
        with out_jsonl.open("w", encoding="utf-8") as f:
            for r in final_results:
                f.write(json.dumps(r, ensure_ascii=False) + "\n")
    finally:
        if appdata_sts2.exists():
            restore_default_profile(appdata_sts2, backup_root)
            print("[Bench] Restored default profile cleanly.")

    batch_wall = round(time.time() - batch_t0, 2)
    print_summary([r for r in ordered_results if r is not None], out_jsonl, batch_wall, workers)

    report_script = Path(__file__).with_name("format_bench_report.py")
    if report_script.exists():
        try:
            proc = subprocess.run(
                [sys.executable, str(report_script), str(run_dir)],
                check=False,
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
            )
            audit_report = run_dir / "audit_report.md"
            if proc.returncode == 0 and audit_report.exists():
                print(f"[Bench] Audit Report: {audit_report}")
            elif proc.stderr:
                print(f"[Bench] Audit report warning: {proc.stderr.strip()}", file=sys.stderr)
        except Exception as ex:
            print(f"[Bench] Failed generating audit report: {ex}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
