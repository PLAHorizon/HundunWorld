import re, sys, statistics as st

PATH = r"C:/tmp/camera_diag.txt"
pat = re.compile(
    r"t=(?P<t>[-\d.]+) cam=\((?P<cx>[-\d.]+),(?P<cy>[-\d.]+),(?P<cz>[-\d.]+)\) "
    r"focus=\((?P<fx>[-\d.]+),(?P<fy>[-\d.]+),(?P<fz>[-\d.]+)\) "
    r"d=(?P<d>[-\d.]+) pitch=(?P<pitch>[-\d.]+) yaw=(?P<yaw>[-\d.]+) "
    r"camAboveTerrain=(?P<above>[-\d.]+|NaN) losBlocked=(?P<los>\d) "
    r"losDist=(?P<losd>[-\d.]+) losOwner=(?P<owner>\S+)"
)

sessions = []
cur = []
raw_lines = 0
with open(PATH, "r", encoding="utf-8", errors="replace") as f:
    for line in f:
        if "OnStart alive" in line:
            if cur:
                sessions.append(cur)
            cur = []
            continue
        m = pat.search(line)
        if m:
            raw_lines += 1
            d = m.groupdict()
            for k in ("t", "cx", "cy", "cz", "fx", "fy", "fz", "d", "pitch", "yaw", "losd"):
                d[k] = float(d[k])
            d["above"] = float("nan") if d["above"] == "NaN" else float(d["above"])
            d["los"] = int(d["los"])
            cur.append(d)
if cur:
    sessions.append(cur)

print("parsed_samples=%d sessions=%d" % (raw_lines, len(sessions)))
for i, s in enumerate(sessions):
    print("  session[%d] n=%d t=%.1f..%.1f" % (i, len(s), s[0]["t"], s[-1]["t"]))

# Analyze only the largest / most recent sessions with real data
def report(name, s):
    print("\n=== %s (n=%d, t=%.1f..%.1f) ===" % (name, len(s), s[0]["t"], s[-1]["t"]))
    above = [r["above"] for r in s if r["above"] == r["above"]]
    nan_ct = sum(1 for r in s if r["above"] != r["above"])
    if above:
        neg = [v for v in above if v < 0]
        under50 = [v for v in above if v < 50]
        print("camAboveTerrain: n=%d NaN=%d min=%.1f p05=%.1f median=%.1f max=%.1f" %
              (len(above), nan_ct, min(above), st.quantiles(above, n=20)[0],
               st.median(above), max(above)))
        print("  PENETRATING(<0cm)=%d (%.1f%%)  BELOW_50cm=%d (%.1f%%)" %
              (len(neg), 100.0*len(neg)/len(above), len(under50), 100.0*len(under50)/len(above)))
    los = sum(r["los"] for r in s)
    print("losBlocked=1: %d/%d (%.1f%%)" % (los, len(s), 100.0*los/len(s)))
    ds = [r["d"] for r in s]
    print("distance d: min=%.0f median=%.0f max=%.0f" % (min(ds), st.median(ds), max(ds)))

    # focus Y jumps between consecutive samples (this is character Y + focus offset)
    jumps = []
    camjumps = []
    still = []   # samples where focus barely moved horizontally => stationary character
    for a, b in zip(s, s[1:]):
        dt = b["t"] - a["t"]
        if dt <= 0:
            continue
        dfy = b["fy"] - a["fy"]
        dcy = b["cy"] - a["cy"]
        hdist = ((b["fx"]-a["fx"])**2 + (b["fz"]-a["fz"])**2) ** 0.5
        jumps.append((abs(dfy), a["t"], b["t"], a["fy"], b["fy"], hdist))
        camjumps.append(abs(dcy))
        if hdist < 5.0:
            still.append((abs(dfy), abs(dcy), a["t"]))
    jumps.sort(reverse=True)
    print("focusY |delta| per ~0.5s: median=%.1f p95=%.1f max=%.1f cm" %
          (st.median([j[0] for j in jumps]),
           st.quantiles([j[0] for j in jumps], n=20)[18],
           max(j[0] for j in jumps)))
    print("camY   |delta| per ~0.5s: median=%.1f p95=%.1f max=%.1f cm" %
          (st.median(camjumps), st.quantiles(camjumps, n=20)[18], max(camjumps)))
    print("top 8 focusY jumps (|dY|, t0->t1, fy0->fy1, horizontal move):")
    for j in jumps[:8]:
        print("   %8.1f  t=%.1f->%.1f  fy %.0f->%.0f  hmove=%.1f" % j)
    if still:
        print("STATIONARY character (hmove<5cm): n=%d  focusY|dY| median=%.1f max=%.1f  camY|dY| median=%.1f max=%.1f" %
              (len(still), st.median([x[0] for x in still]), max(x[0] for x in still),
               st.median([x[1] for x in still]), max(x[1] for x in still)))
        worst = sorted(still, reverse=True)[:5]
        print("   worst stationary jitter (focusYdY, camYdY, t): %s" % worst)

big = [s for s in sessions if len(s) >= 50]
for i, s in enumerate(big):
    report("session-with-%d-samples" % len(s), s)