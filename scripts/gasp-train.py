"""GASP 训练场自动训练/遥测对比命令（可重复多轮）。

流程：可选重启 Flax 编辑器（--restart-editor，加载最新 Game/GAS 程序集）→ 清理遥测/探针 →
写标记 auto-login.on / enter-world.on / gasp_course_auto.on → sim_play 启动 World PIE →
等待 PlayerController 自动走完 GaspEnvB_* 连续 course 并写 `=== AutoCourse DONE/STUCK` →
解析 10Hz 遥测为结构化指标 → 归档日志并追加 CSV → 打印多轮对比表；最后停 PIE、清标记。

用法（在仓库根目录）：
  python scripts/gasp-train.py                      # 当前编辑器上跑 1 轮
  python scripts/gasp-train.py --runs 3 --tag v2    # 连跑 3 轮并输出对比表
  python scripts/gasp-train.py --restart-editor     # 改了 C# 后先重启编辑器加载新 DLL
  python scripts/gasp-train.py --compare-last 10    # 只看最近 10 轮历史对比
  python scripts/gasp-train.py --no-pie             # 只打印历史对比表，不跑
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
import re
import statistics
import subprocess
import sys
import time
import urllib.error
import urllib.request
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DATA_DIR = Path(os.environ.get("APPDATA") or (Path.home() / "AppData/Roaming")) / "HundunWorld"
DEFAULT_OUT = ROOT / ".dbg" / "course_train"
RESULTS_CSV = DEFAULT_OUT / "results.csv"
BRIDGE_URL = os.environ.get("HUNDUN_MCP_URL", "http://localhost:21901/mcp")
EDITOR_EXE = r"C:\Program Files (x86)\Flax\Flax_1.13\Binaries\Editor\Win64\Development\FlaxEditor.exe"
PROJECT_DIR = ROOT / "HundunWorld"

HEADERS = {"Content-Type": "application/json",
           "Accept": "application/json, text/event-stream",
           "Mcp-Session-Id": "hundun-agent-flax"}
FIELDS = [
    "time", "tag", "result", "build", "elapsed_s", "wp", "jumps",
    "c_s", "b_s", "a_s", "e_s", "crouch_s", "slide_s", "slide_events",
    "min_vis_h", "hscale", "avg_spd", "c_spd", "idle_s", "rows", "log",
    "dir_turn", "clip_sw", "stall_s", "y_anom", "slope_rows",
]


def bridge(tool: str, args: dict, timeout: float = 120.0):
    payload = {"jsonrpc": "2.0", "id": 2, "method": "tools/call",
               "params": {"name": tool, "arguments": args}}
    req = urllib.request.Request(BRIDGE_URL, data=json.dumps(payload).encode("utf-8"),
                                 headers=HEADERS, method="POST")
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        body = resp.read().decode("utf-8", "replace")
    for line in body.splitlines():
        if line.startswith("data: "):
            body = line[6:]
            break
    out = json.loads(body)
    res = out.get("result", out)
    if isinstance(res, dict) and isinstance(res.get("content"), list) and res["content"]:
        text = res["content"][0].get("text", "")
        try:
            data = json.loads(text)
        except Exception:
            return {"raw": text}
        if data.get("success") is False:
            raise RuntimeError(f"{tool}: {text[:300]}")
        return data
    return res


def bridge_alive() -> bool:
    try:
        bridge("sim_status", {}, timeout=10)
        return True
    except Exception:
        return False


def sim_play_mode() -> bool:
    try:
        return bool(bridge("sim_status", {}, timeout=10).get("data", {}).get("isPlayMode"))
    except Exception:
        return False


def restart_editor(wait_seconds: int = 240):
    """关掉旧 FlaxEditor（释放旧 DLL/Vault 锁）并用 WMI 启动新进程，等待 MCP 桥恢复。"""
    ps = f"""
$p = Get-Process FlaxEditor -ErrorAction SilentlyContinue
if ($p) {{
  $null = $p.CloseMainWindow()
  Start-Sleep -Seconds 3
  $p2 = Get-Process FlaxEditor -ErrorAction SilentlyContinue
  if ($p2) {{ Stop-Process -Id $p2.Id -Force; Start-Sleep -Seconds 2 }}
}}
Start-Sleep -Seconds 2
$cmd = '{EDITOR_EXE.replace("'", "''")} -project "{str(PROJECT_DIR).replace("'", "''")}"'
$r = ([wmiclass]'Win32_Process').Create($cmd)
"Create: $($r.ReturnValue) pid=$($r.ProcessId)"
"""
    r = subprocess.run(["powershell", "-NoProfile", "-Command", ps],
                       capture_output=True, text=True, timeout=120)
    print("[editor]", (r.stdout or r.stderr).strip()[:200], flush=True)
    t0 = time.time()
    while time.time() - t0 < wait_seconds:
        time.sleep(2)
        if bridge_alive():
            print(f"[editor] MCP bridge ready after {time.time() - t0:.0f}s", flush=True)
            return True
    return False


def ensure_markers():
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    for name in ("auto-login.on", "enter-world.on", "gasp_course_auto.on"):
        (DATA_DIR / name).write_text("", encoding="utf-8")


def remove_markers():
    for name in ("auto-login.on", "enter-world.on", "gasp_course_auto.on"):
        try:
            (DATA_DIR / name).unlink()
        except FileNotFoundError:
            pass


def stop_pie(timeout: float = 20.0):
    try:
        bridge("sim_stop", {"timeoutMs": int(timeout * 1000)}, timeout=timeout + 15)
    except Exception:
        pass
    t0 = time.time()
    while time.time() - t0 < timeout:
        if not sim_play_mode():
            return True
        time.sleep(1)
    return not sim_play_mode()


def parse_num(value: str, default: float = 0.0) -> float:
    try:
        return float(value)
    except Exception:
        return default


def parse_telemetry(log_path: Path):
    if not log_path.exists():
        return None, []
    text = log_path.read_text(encoding="utf-8", errors="replace")
    lines = [l.strip().lstrip("\ufeff") for l in text.splitlines() if l.strip()]
    summary = None
    rows = []
    for l in lines:
        if l.startswith("=== AutoCourse"):
            m = re.search(r"===\s*AutoCourse\s+(start|DONE|STUCK)\b(.*?)===", l)
            if m and m.group(1) in ("DONE", "STUCK"):
                body = m.group(2)
                summary = {
                    "result": m.group(1),
                    "elapsed": parse_num((re.search(r"elapsed=([0-9.]+)s", body) or [None, "0"])[1]),
                    "wp": int(parse_num((re.search(r"wp=(\d+)", body) or [None, "0"])[1])),
                    "jumps": int(parse_num((re.search(r"jumps=(\d+)", body) or [None, "0"])[1])),
                }
            continue
        if not l.startswith("[CourseTrain]"):
            continue
        d = {"mode": "", "clip": "", "ceil": "", "clr": ""}
        for m in re.finditer(r"(\w+)=\(([-0-9.,]+)\)", l):
            vals = tuple(float(v) for v in m.group(2).split(","))
            d[m.group(1)] = vals
        for m in re.finditer(r"(\w+)=([-0-9.]+)", l):
            if m.group(1) not in d and m.group(1) not in ("mode", "clip", "ceil", "clr"):
                d[m.group(1)] = float(m.group(2))
        for k in ("mode", "clip", "ceil", "clr"):
            m = re.search(rf"{k}=(\S*)", l)
            if m:
                d[k] = m.group(1)
        if "pos" in d and "t" in d:
            rows.append(d)
    return summary, rows


def region_stats(rows, pred):
    sel = [d["t"] for d in rows if pred(d)]
    if not sel:
        return 0.0
    return round(max(0.0, max(sel) - min(sel) + 0.1), 1)


def build_metrics(summary, rows, tag, log_rel, build_stamp):
    res = {k: "" for k in FIELDS}
    res.update({"time": datetime.now().strftime("%Y-%m-%d %H:%M:%S"), "tag": tag,
                "build": build_stamp, "log": log_rel, "rows": len(rows)})
    if not summary:
        res["result"] = "NO_SUMMARY"
        return res
    res["result"] = summary["result"]
    res["elapsed_s"] = f"{summary['elapsed']:.1f}"
    res["wp"] = summary["wp"]
    res["jumps"] = summary["jumps"]

    def pos_xy(d):
        p = d["pos"]
        return p[0], p[2]

    res["c_s"] = region_stats(rows, lambda d: 5400 <= pos_xy(d)[0] <= 6450 and -15420 <= pos_xy(d)[1] <= -14160)
    res["b_s"] = region_stats(rows, lambda d: 4650 <= pos_xy(d)[0] <= 5100 and -14730 <= pos_xy(d)[1] <= -14020)
    res["a_s"] = region_stats(rows, lambda d: 4740 <= pos_xy(d)[0] <= 5000 and -15620 <= pos_xy(d)[1] <= -14750)
    res["e_s"] = region_stats(rows, lambda d: abs(pos_xy(d)[0] - 5900) <= 280 and -17100 <= pos_xy(d)[1] <= -16060)

    crouch_rows = [d for d in rows if d.get("autoCrouch", 0) > 0 or d.get("crouch", 0) > 0]
    slide_rows = [d for d in rows if d.get("slide", 0) > 0]
    res["crouch_s"] = round(len(crouch_rows) * 0.1, 1)
    res["slide_s"] = round(len(slide_rows) * 0.1, 1)
    ev = 0
    prev = 0
    for d in rows:
        cur = int(d.get("slide", 0) > 0)
        if cur and not prev:
            ev += 1
        prev = cur
    res["slide_events"] = ev
    vis = [d for d in rows if "visH" in d and d.get("visH", 0) > 1 and (d.get("crouch", 0) > 0 or d.get("slide", 0) > 0)]
    if vis:
        vmin = min(vis, key=lambda d: d["visH"])
        res["min_vis_h"] = f"{vmin['visH']:.0f}"
        res["hscale"] = f"{vmin.get('hScale', 1.0):.2f}"

    moving = [d for d in rows if d.get("spd", 0) > 10]
    res["avg_spd"] = f"{sum(d['spd'] for d in moving) / len(moving):.0f}" if moving else "0"
    c_rows = [d for d in rows if 5400 <= pos_xy(d)[0] <= 6450 and -15420 <= pos_xy(d)[1] <= -14160 and d.get("spd", 0) > 5]
    res["c_spd"] = f"{sum(d['spd'] for d in c_rows) / len(c_rows):.0f}" if c_rows else "0"
    idle_rows = [d for d in rows if d.get("mode") in ("Idle", "CrouchIdle") and d.get("spd", 0) < 5]
    res["idle_s"] = round(len(idle_rows) * 0.1, 1)

    # 动作自然度/稳定性指标：方向抖动、剪辑切换频率、非落地低速停顿、异常高度、平坡误播 Slope 剪辑
    if len(rows) >= 2:
        dur = max(0.1, rows[-1]["t"] - rows[0]["t"])
        turn = 0.0
        prev = None
        for d in rows:
            dx, dz = d.get("dir", (0.0, 0.0))[:2]
            ln = (dx * dx + dz * dz) ** 0.5
            if ln > 0.05:
                cur = (dx / ln, dz / ln)
                if prev is not None:
                    dot = max(-1.0, min(1.0, cur[0] * prev[0] + cur[1] * prev[1]))
                    turn += math.degrees(math.acos(dot))
                prev = cur
            else:
                prev = None
        res["dir_turn"] = f"{turn / dur:.1f}"
    clamp_rows = sum(1 for a, b in zip(rows, rows[1:]) if a.get("clip") and b.get("clip") and a["clip"] != b["clip"])
    res["clip_sw"] = f"{clamp_rows / dur:.2f}" if len(rows) >= 2 else "0"
    st = [d for d in rows if d.get("t", 0) - rows[0].get("t", 0) > 3.0
          and d.get("spd", 0) < 12 and d.get("mode") not in ("Land", "Fall", "")]
    res["stall_s"] = round(len(st) * 0.1, 1)
    res["y_anom"] = sum(1 for d in rows
                        if 30 < d.get("pos", (0, 0, 0))[1] < 150
                        and d.get("mode") not in ("Jump", "Fall", "Land"))
    res["slope_rows"] = sum(1 for d in rows if "Slope" in str(d.get("clip", "")))
    return res


def load_results(csv_path: Path):
    if not csv_path.exists():
        return []
    with csv_path.open("r", encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def save_result(csv_path: Path, row: dict):
    csv_path.parent.mkdir(parents=True, exist_ok=True)
    rows = load_results(csv_path)
    rows.append(row)
    with csv_path.open("w", encoding="utf-8-sig", newline="") as f:
        w = csv.DictWriter(f, fieldnames=FIELDS, extrasaction="ignore")
        w.writeheader()
        for r in rows:
            w.writerow({k: r.get(k, "") for k in FIELDS})


def print_table(rows):
    if not rows:
        print("(no training results yet)")
        return
    header = ["时间", "tag", "结果", "build", "总耗时s", "C阵s", "B廊s", "A廊s", "E檐s",
              "跳", "蹲s", "滑s", "最低身位", "缩比", "均速", "C均速", "Idle s"]
    keys = ["time", "tag", "result", "build", "elapsed_s", "c_s", "b_s", "a_s", "e_s",
            "jumps", "crouch_s", "slide_s", "min_vis_h", "hscale", "avg_spd", "c_spd", "idle_s"]
    out = [header]
    for r in rows:
        vals = []
        for k in keys:
            v = str(r.get(k, ""))
            if k == "time" and len(v) >= 19:
                v = v[5:16]
            vals.append(v)
        out.append(vals)
    widths = [max(len(str(row[i])) for row in out) for i in range(len(header))]
    def fmt(row):
        return "| " + " | ".join(str(c).ljust(widths[i]) for i, c in enumerate(row)) + " |"
    print(fmt(out[0]))
    print("|" + "|".join("-" * (w + 2) for w in widths) + "|")
    for row in out[1:]:
        print(fmt(row))


def print_summary(rows):
    done = [r for r in rows if r.get("result") == "DONE"]
    if not rows:
        return
    ok = len(done)
    print(f"\n=== 汇总：{len(rows)} 轮中 DONE {ok}（{ok * 100.0 / len(rows):.0f}%），STUCK/失败 {len(rows) - ok} ===")
    fields = ["elapsed_s", "a_s", "b_s", "c_s", "e_s", "crouch_s", "slide_s",
              "min_vis_h", "avg_spd", "c_spd", "idle_s", "stall_s",
              "dir_turn", "clip_sw", "slope_rows", "y_anom", "jumps"]
    labels = ["总耗时s", "A廊s", "B廊s", "C阵s", "E檐s", "蹲伏s", "滑铲s",
              "最低身位cm", "均速", "C均速", "Idle s", "停顿s",
              "方向抖动°/s", "剪辑切换/s", "Slope行", "高度异常", "跳栏"]
    src = done if done else rows
    out = [["指标", "均值", "标准差", "最小", "最大", "样本"]]
    for f, lab in zip(fields, labels):
        vals = []
        for r in src:
            try:
                vals.append(float(r.get(f, "")))
            except Exception:
                pass
        if not vals:
            continue
        mean = statistics.mean(vals)
        sd = statistics.pstdev(vals) if len(vals) > 1 else 0.0
        out.append([lab, f"{mean:.2f}", f"{sd:.2f}", f"{min(vals):.2f}", f"{max(vals):.2f}", str(len(vals))])
    widths = [max(len(str(row[i])) for row in out) for i in range(len(out[0]))]
    def fmt(row):
        return "| " + " | ".join(str(c).ljust(widths[i]) for i, c in enumerate(row)) + " |"
    print(fmt(out[0]))
    print("|" + "|".join("-" * (w + 2) for w in widths) + "|")
    for row in out[1:]:
        print(fmt(row))


def build_stamp():
    p = ROOT / "HundunWorld" / "Binaries" / "GameEditorTarget" / "Windows" / "x64" / "Debug" / "Game.CSharp.dll"
    try:
        return datetime.fromtimestamp(p.stat().st_mtime).strftime("%m-%d %H:%M")
    except Exception:
        return "-"


def run_once(idx: int, total: int, args, build_str: str) -> dict:
    train_log = DATA_DIR / "gasp_course_train.log"
    probe_log = DATA_DIR / "gasp_course_probe.log"
    for p in (train_log, probe_log):
        try:
            p.unlink()
        except FileNotFoundError:
            pass
    stop_pie()
    ensure_markers()
    started = False
    for attempt in range(3):
        try:
            print(f"[run {idx}/{total}] sim_play (attempt {attempt + 1}) ...", flush=True)
            bridge("sim_play", {"mode": "scenes", "timeoutMs": 120000}, timeout=140)
        except Exception as e:
            print(f"[run {idx}/{total}] sim_play error: {str(e)[:160]}", flush=True)
        time.sleep(2)
        if sim_play_mode():
            started = True
            break
        time.sleep(2)
    if not started:
        print(f"[run {idx}/{total}] PIE did not start", flush=True)
    t0 = time.time()
    summary = None
    rows = []
    while time.time() - t0 < args.timeout:
        if train_log.exists():
            summary, rows = parse_telemetry(train_log)
            if summary:
                break
        time.sleep(1.5)
        elapsed = time.time() - t0
        if int(elapsed) % 20 == 0 and abs(elapsed - round(elapsed)) < 1.6:
            print(f"[run {idx}/{total}] waiting telemetry {elapsed:.0f}s ...", flush=True)
    if train_log.exists():
        summary, rows = parse_telemetry(train_log)
    if not summary:
        print(f"[run {idx}/{total}] timeout/failed (no DONE/STUCK in {args.timeout}s)", flush=True)
        if probe_log.exists():
            tail = probe_log.read_text(encoding="utf-8", errors="replace").splitlines()[-4:]
            for l in tail:
                print("   probe:", l[:160], flush=True)

    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    args.out_dir.mkdir(parents=True, exist_ok=True)
    log_rel = ""
    if train_log.exists():
        dst = args.out_dir / f"run_{stamp}_{idx}{('_' + args.tag) if args.tag else ''}.log"
        dst.write_bytes(train_log.read_bytes())
        log_rel = str(dst.relative_to(ROOT)).replace("\\", "/")
    if probe_log.exists() and probe_log.stat().st_size > 0:
        dstp = args.out_dir / f"probe_{stamp}_{idx}.log"
        dstp.write_bytes(probe_log.read_bytes())
    res = build_metrics(summary, rows, args.tag, log_rel, build_str)
    save_result(RESULTS_CSV, res)
    print(f"[run {idx}/{total}] {res['result']} elapsed={res['elapsed_s']}s wp={res['wp']} "
          f"C={res['c_s']}s slide={res['slide_s']}s minVis={res['min_vis_h']}cm log={log_rel}", flush=True)
    return res


def main():
    ap = argparse.ArgumentParser(description="GASP training course auto-run + comparison table")
    ap.add_argument("--runs", type=int, default=1, help="number of PIE runs in this invocation")
    ap.add_argument("--tag", default="", help="optional tag stored in CSV/table")
    ap.add_argument("--timeout", type=int, default=240, help="per-run telemetry timeout seconds")
    ap.add_argument("--restart-editor", action="store_true", help="restart FlaxEditor first (load new DLLs)")
    ap.add_argument("--compare-last", type=int, default=10, help="rows in comparison table (default 10)")
    ap.add_argument("--out-dir", default=str(DEFAULT_OUT), help="archive/CSV directory")
    ap.add_argument("--keep-pie", action="store_true", help="leave PIE running after last run")
    ap.add_argument("--keep-markers", action="store_true", help="do not delete automation markers")
    ap.add_argument("--no-pie", action="store_true", help="only print historical comparison table")
    args = ap.parse_args()
    args.out_dir = Path(args.out_dir).resolve()
    global RESULTS_CSV
    RESULTS_CSV = args.out_dir / "results.csv"

    if args.no_pie:
        rows = load_results(RESULTS_CSV)
        sl = rows[-args.compare_last:]
        print_table(sl)
        print_summary(sl)
        return 0

    if args.restart_editor:
        if not restart_editor():
            print("ERROR: editor bridge not reachable after restart", file=sys.stderr)
            return 2
    elif not bridge_alive():
        print(f"ERROR: MCP bridge {BRIDGE_URL} unreachable; start FlaxEditor or pass --restart-editor",
              file=sys.stderr)
        return 2

    build_str = build_stamp()
    batch = []
    try:
        for i in range(1, max(1, args.runs) + 1):
            batch.append(run_once(i, max(1, args.runs), args, build_str))
    finally:
        if not args.keep_pie:
            stop_pie()
        if not args.keep_markers:
            remove_markers()

    print()
    print(f"=== 本次 {len(batch)} 轮结果 / 最近 {args.compare_last} 轮对比 ===")
    history = load_results(RESULTS_CSV)
    sl = history[-args.compare_last:]
    print_table(sl)
    print_summary(sl)
    return 0


if __name__ == "__main__":
    sys.exit(main())
