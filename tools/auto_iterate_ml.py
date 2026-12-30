#!/usr/bin/env python3
"""
Unattended Champion-vs-Challenger Overworld ML Self-Iteration Orchestrator (v4.5.0).

Loop per iteration k = 1..max_iters:
  1. Explore: run N headless games with current Champion + decaying epsilon-softmax exploration
  2. Train:   run tools/train_overworld_value.py -> ml_models/challenger_iter_{k}.json
  3. Gate:    paired blind evaluation (explore_eps=0) on identical unseen seeds for Champion vs Challenger;
              promote Challenger atomically to ml_models/overworld_value_champion.json (and live mods folder)
              ONLY if error rate <= 3% and win-rate gain / McNemar paired criterion passes.
  4. Record:  append to ml_models/iteration_history.jsonl and regenerate ml_models/iteration_scoreboard.md
"""

from __future__ import annotations

import argparse
import datetime
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import time
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parent.parent
MODELS_DIR = ROOT / "ml_models"
LEGACY_CHAMPION_PATH = MODELS_DIR / "overworld_value_champion.json"
LIVE_MOD_DIR = pathlib.Path(r"D:\Steam\steamapps\common\Slay the Spire 2\mods\Sts2Trainer")
ACT3_BOSSES = {"QUEEN_BOSS", "TEST_SUBJECT_BOSS", "AEONGLASS_BOSS"}


def _utf8_env() -> dict[str, str]:
    env = dict(os.environ)
    env["PYTHONIOENCODING"] = "utf-8"
    env["PYTHONUTF8"] = "1"
    return env


def run_cmd_capture_jsonl(cmd: list[str]) -> tuple[int, pathlib.Path | None]:
    print(f"[AUTO] Executing: {' '.join(cmd)}", flush=True)
    proc = subprocess.Popen(
        cmd,
        cwd=str(ROOT),
        env=_utf8_env(),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    jsonl_path: pathlib.Path | None = None
    assert proc.stdout is not None
    for line in proc.stdout:
        print(line, end="", flush=True)
        m = re.search(r"JSONL Output:\s*(.+?)\s*$", line)
        if m:
            cand = pathlib.Path(m.group(1).strip())
            if cand.exists():
                jsonl_path = cand
    rc = proc.wait()
    return rc, jsonl_path


def extract_f48_entry_hp(run_dir: pathlib.Path, seed: str, character: str, ascension: int) -> int | None:
    af = run_dir / f"seed_{seed}_{character}_A{ascension}_audit.jsonl"
    if not af.exists():
        return None
    for ln in af.read_text(encoding="utf-8", errors="replace").splitlines():
        if '"combat_end"' not in ln:
            continue
        try:
            ev = json.loads(ln)
        except json.JSONDecodeError:
            continue
        dt = ev.get("data") or {}
        if dt.get("encounter") in ACT3_BOSSES:
            hp = dt.get("start_hp")
            if hp is not None:
                return int(hp)
    return None


def summarize_eval_batch(jsonl_path: pathlib.Path | None, character: str, ascension: int) -> dict[str, Any]:
    if jsonl_path is None or not jsonl_path.exists():
        return {"total": 0, "valid": 0, "wins": 0, "errors": 0, "win_rate": 0.0, "err_rate": 1.0, "f48_avg_hp": 0.0, "by_seed": {}}

    by_seed: dict[str, dict[str, Any]] = {}
    f48_hps: list[int] = []
    run_dir = jsonl_path.parent
    total = 0
    errors = 0
    valid = 0
    wins = 0

    for ln in jsonl_path.read_text(encoding="utf-8", errors="replace").splitlines():
        if not ln.strip():
            continue
        try:
            r = json.loads(ln)
        except json.JSONDecodeError:
            continue
        total += 1
        seed = str(r.get("seed", ""))
        outcome = str(r.get("outcome", ""))
        is_win = bool(r.get("victory"))
        if is_win or outcome == "defeat":
            valid += 1
            if is_win:
                wins += 1
            by_seed[seed] = {"victory": is_win, "outcome": outcome}
            hp48 = extract_f48_entry_hp(run_dir, seed, character.upper(), ascension)
            if hp48 is not None:
                f48_hps.append(hp48)
        else:
            errors += 1

    return {
        "jsonl": str(jsonl_path),
        "total": total,
        "valid": valid,
        "wins": wins,
        "errors": errors,
        "win_rate": (wins / valid) if valid > 0 else 0.0,
        "err_rate": (errors / total) if total > 0 else 1.0,
        "f48_avg_hp": (sum(f48_hps) / len(f48_hps)) if f48_hps else 0.0,
        "by_seed": by_seed,
    }


def compute_mcnemar_net(champ_by_seed: dict[str, dict[str, Any]], chal_by_seed: dict[str, dict[str, Any]]) -> tuple[int, int, int, int]:
    paired = 0
    chal_only = 0
    champ_only = 0
    for seed, c_rec in champ_by_seed.items():
        if seed not in chal_by_seed:
            continue
        paired += 1
        cw = bool(c_rec["victory"])
        nw = bool(chal_by_seed[seed]["victory"])
        if nw and not cw:
            chal_only += 1
        elif cw and not nw:
            champ_only += 1
    return paired, chal_only, champ_only, chal_only - champ_only


def atomic_promote(src_model: pathlib.Path, dst_champion: pathlib.Path) -> None:
    dst_champion.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = dst_champion.with_suffix(".json.tmp")
    shutil.copy2(src_model, tmp_path)
    os.replace(tmp_path, dst_champion)
    if LIVE_MOD_DIR.exists():
        live_dst = LIVE_MOD_DIR / dst_champion.name
        live_tmp = live_dst.with_suffix(".json.tmp")
        shutil.copy2(src_model, live_tmp)
        os.replace(live_tmp, live_dst)
        print(f"[AUTO] Hot-copied champion to live mod dir: {live_dst}", flush=True)


def write_scoreboard(history: list[dict[str, Any]], scoreboard_path: pathlib.Path, character: str) -> None:
    lines = [
        f"# Overworld ML 自迭代记分板（{character} · Champion vs Challenger）",
        "",
        "| 轮次 | 时间 | 探索ε | 冠军胜率 | 挑战者胜率 | Δ胜率 | 配对净胜 (挑战/冠军) | F48均血 (冠→挑) | 报错率 | 结果 |",
        "| :---: | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |",
    ]
    for h in history:
        status = "✅ 晋升" if h.get("promoted") else "⏸ 拒绝"
        lines.append(
            f"| I{h['iter']} | {h['timestamp']} | `{h['explore_eps']:.3f}` | "
            f"`{h['champ_wr']*100:.1f}%` ({h['champ_wins']}/{h['champ_valid']}) | "
            f"`{h['chal_wr']*100:.1f}%` ({h['chal_wins']}/{h['chal_valid']}) | "
            f"`{(h['chal_wr']-h['champ_wr'])*100:+.1f}%` | "
            f"`{h['mcnemar_net']:+d}` ({h['chal_only_wins']}/{h['champ_only_wins']}) | "
            f"`{h['champ_f48_hp']:.1f}` → `{h['chal_f48_hp']:.1f}` | "
            f"`{h['chal_err_rate']*100:.1f}%` | {status} |"
        )
    scoreboard_path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="Unattended Champion-vs-Challenger Overworld ML Self-Iteration Loop.")
    parser.add_argument("--character", default="IRONCLAD")
    parser.add_argument("--ascension", type=int, default=10)
    parser.add_argument("--workers", type=int, default=5)
    parser.add_argument("--timeout", type=int, default=420)
    parser.add_argument("--max-iters", type=int, default=3)
    parser.add_argument("--explore-runs", type=int, default=200)
    parser.add_argument("--eval-runs", type=int, default=120)
    parser.add_argument("--explore-eps", type=float, default=0.15)
    parser.add_argument("--explore-decay", type=float, default=0.75)
    parser.add_argument("--explore-temp", type=float, default=12.0)
    parser.add_argument("--ml-alpha", type=float, default=160.0)
    parser.add_argument("--min-wr-gain", type=float, default=0.015)
    parser.add_argument("--max-consecutive-rejects", type=int, default=2)
    parser.add_argument("--bootstrap-champion", action="store_true", help="Train initial champion from existing logs before Iter 1 (default: False, starts from NONE pure rules).")
    parser.add_argument("--shutdown", action="store_true", help="Run 'shutdown /s /t 60' after all iterations finish cleanly.")
    parser.add_argument("--game-exe", default=None)
    args = parser.parse_args()

    MODELS_DIR.mkdir(parents=True, exist_ok=True)
    char_upper = args.character.strip().upper()
    char_slug = char_upper.lower()
    champion_path = MODELS_DIR / f"overworld_value_{char_slug}.json"
    history_path = MODELS_DIR / f"iteration_history_{char_slug}.jsonl"
    scoreboard_path = MODELS_DIR / f"iteration_scoreboard_{char_slug}.md"
    run_bench_script = str(ROOT / "tools" / "run_benchmark.py")
    train_script = str(ROOT / "tools" / "train_overworld_value.py")

    if char_slug == "ironclad" and not champion_path.exists() and LEGACY_CHAMPION_PATH.exists():
        shutil.copy2(LEGACY_CHAMPION_PATH, champion_path)
        print(f"[AUTO] Seeded {champion_path.name} from legacy {LEGACY_CHAMPION_PATH.name}", flush=True)

    if args.bootstrap_champion and not champion_path.exists():
        print(f"[AUTO] Bootstrapping initial {char_upper} champion from historical logs...", flush=True)
        boot_report = MODELS_DIR / f"overworld_value_{char_slug}_report.md"
        rc = subprocess.call([
            sys.executable, train_script,
            "--character", char_upper,
            "--ascension", str(args.ascension),
            "--out-model", str(champion_path),
            "--out-report", str(boot_report),
        ], cwd=str(ROOT), env=_utf8_env())
        if rc != 0:
            print("[AUTO] Bootstrap training failed.", file=sys.stderr)
            return rc

    history: list[dict[str, Any]] = []
    if history_path.exists():
        for ln in history_path.read_text(encoding="utf-8", errors="replace").splitlines():
            if ln.strip():
                try:
                    history.append(json.loads(ln))
                except json.JSONDecodeError:
                    pass

    consecutive_rejects = 0
    for k in range(1, args.max_iters + 1):
        ts = datetime.datetime.now().strftime("%m%d%H%M")
        eps_k = round(args.explore_eps * (args.explore_decay ** (k - 1)), 4)
        champ_arg = str(champion_path) if champion_path.exists() else "NONE"
        chal_path = MODELS_DIR / f"challenger_{char_slug}_iter_{k}.json"
        chal_report = MODELS_DIR / f"challenger_{char_slug}_iter_{k}_report.md"

        print(f"\n========== ML SELF-ITERATION {k}/{args.max_iters} [{char_upper}] (champion={champ_arg}, eps={eps_k}) ==========", flush=True)

        # Phase 1: Exploration collection
        explore_cmd = [
            sys.executable, run_bench_script,
            "--character", char_upper,
            "--ascension", str(args.ascension),
            "--workers", str(args.workers),
            "--clairvoyant",
            "--timeout", str(args.timeout),
            "--ml-model", champ_arg,
            "--ml-alpha", str(args.ml_alpha),
            "--explore-eps", str(eps_k),
            "--explore-temp", str(args.explore_temp),
            "--seed-prefix", f"MLXP_{char_upper[:2]}_I{k}_{ts}_",
            "--count", str(args.explore_runs),
        ]
        if args.game_exe:
            explore_cmd.extend(["--game-exe", args.game_exe])
        rc_exp, _ = run_cmd_capture_jsonl(explore_cmd)
        if rc_exp != 0:
            print(f"[AUTO] WARNING: explore batch exited with code {rc_exp}, continuing to train...", file=sys.stderr)

        # Phase 2: Train challenger
        train_cmd = [
            sys.executable, train_script,
            "--character", char_upper,
            "--ascension", str(args.ascension),
            "--out-model", str(chal_path),
            "--out-report", str(chal_report),
        ]
        rc_tr = subprocess.call(train_cmd, cwd=str(ROOT), env=_utf8_env())
        if rc_tr != 0 or not chal_path.exists():
            print(f"[AUTO] ERROR: training challenger failed (rc={rc_tr}). Stopping.", file=sys.stderr)
            return rc_tr or 1

        # Phase 3: Paired blind gate (identical unseen seeds, explore_eps=0)
        blind_seeds = [f"MLBLIND_{char_upper[:2]}_I{k}_{ts}_{i}" for i in range(1, args.eval_runs + 1)]
        champ_eval_cmd = [
            sys.executable, run_bench_script,
            "--character", char_upper,
            "--ascension", str(args.ascension),
            "--workers", str(args.workers),
            "--clairvoyant",
            "--timeout", str(args.timeout),
            "--ml-model", champ_arg,
            "--ml-alpha", str(args.ml_alpha),
            "--explore-eps", "0",
            "--seeds", *blind_seeds,
        ]
        chal_eval_cmd = [
            sys.executable, run_bench_script,
            "--character", char_upper,
            "--ascension", str(args.ascension),
            "--workers", str(args.workers),
            "--clairvoyant",
            "--timeout", str(args.timeout),
            "--ml-model", str(chal_path),
            "--ml-alpha", str(args.ml_alpha),
            "--explore-eps", "0",
            "--seeds", *blind_seeds,
        ]
        if args.game_exe:
            champ_eval_cmd.extend(["--game-exe", args.game_exe])
            chal_eval_cmd.extend(["--game-exe", args.game_exe])

        _, champ_jsonl = run_cmd_capture_jsonl(champ_eval_cmd)
        _, chal_jsonl = run_cmd_capture_jsonl(chal_eval_cmd)

        champ_stat = summarize_eval_batch(champ_jsonl, char_upper, args.ascension)
        chal_stat = summarize_eval_batch(chal_jsonl, char_upper, args.ascension)
        paired, chal_only, champ_only, mcnemar_net = compute_mcnemar_net(champ_stat["by_seed"], chal_stat["by_seed"])

        wr_gain = chal_stat["win_rate"] - champ_stat["win_rate"]
        promoted = (
            chal_stat["valid"] > 0
            and chal_stat["err_rate"] <= 0.03
            and (
                wr_gain >= args.min_wr_gain
                or (
                    chal_stat["win_rate"] >= champ_stat["win_rate"]
                    and mcnemar_net >= 3
                    and chal_stat["f48_avg_hp"] >= champ_stat["f48_avg_hp"] - 0.5
                )
            )
        )

        if promoted:
            atomic_promote(chal_path, champion_path)
            consecutive_rejects = 0
            print(f"[AUTO] PROMOTED {chal_path.name} -> {champion_path.name} (dWR={wr_gain*100:+.1f}%, net={mcnemar_net:+d})", flush=True)
        else:
            consecutive_rejects += 1
            print(f"[AUTO] REJECTED {chal_path.name} (dWR={wr_gain*100:+.1f}%, net={mcnemar_net:+d}, err={chal_stat['err_rate']*100:.1f}%, consecutive={consecutive_rejects})", flush=True)

        rec = {
            "iter": k,
            "character": char_upper,
            "timestamp": datetime.datetime.now().isoformat(timespec="seconds"),
            "champion_before": champ_arg,
            "challenger": str(chal_path),
            "explore_eps": eps_k,
            "ml_alpha": args.ml_alpha,
            "champ_valid": champ_stat["valid"],
            "champ_wins": champ_stat["wins"],
            "champ_wr": round(champ_stat["win_rate"], 4),
            "champ_err_rate": round(champ_stat["err_rate"], 4),
            "champ_f48_hp": round(champ_stat["f48_avg_hp"], 2),
            "chal_valid": chal_stat["valid"],
            "chal_wins": chal_stat["wins"],
            "chal_wr": round(chal_stat["win_rate"], 4),
            "chal_err_rate": round(chal_stat["err_rate"], 4),
            "chal_f48_hp": round(chal_stat["f48_avg_hp"], 2),
            "paired_runs": paired,
            "chal_only_wins": chal_only,
            "champ_only_wins": champ_only,
            "mcnemar_net": mcnemar_net,
            "promoted": promoted,
        }
        history.append(rec)
        with history_path.open("a", encoding="utf-8") as fh:
            fh.write(json.dumps(rec, ensure_ascii=False) + "\n")
        write_scoreboard(history, scoreboard_path, char_upper)

        if consecutive_rejects >= args.max_consecutive_rejects:
            print(f"[AUTO] Early stop: reached {consecutive_rejects} consecutive rejected iterations.", flush=True)
            break

    if args.shutdown:
        print("[AUTO] Triggering system shutdown in 60 seconds (shutdown /s /t 60)...", flush=True)
        subprocess.call(["shutdown", "/s", "/t", "60"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
