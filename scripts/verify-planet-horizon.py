"""球形地平线曲率判据：从一张"天空在上、地表在下"的截图里量地平线的矢高。

为什么要它：§13.79 把中远景壳挂进 World.scene 之后，"球形曲率可见"不能靠人眼看截图。
这条只量一件事——地平线是不是一条**向两侧下垂**的弧，以及弧的矢高有多少像素。
近景切平面/平地的地平线矢高≈0；球面从高处看会明显>0。

用法：
  python scripts/verify-planet-horizon.py <png> [--min-sagitta 20] [--max-residual 3]
  python scripts/verify-planet-horizon.py <png> --decay
  python scripts/verify-planet-horizon.py <png> --cutoff-check
  python scripts/verify-planet-horizon.py <png> --decay --cutoff-check --min-sagitta 20
  python scripts/verify-planet-horizon.py --self-test

判据（矢高，默认检查）：
  1) 每一列都要找到地平线（找不到列 < 2%）；
  2) 拟合抛物线的 RMS 残差 ≤ max_residual（否则不是一条光滑弧）；
  3) 矢高 sagitta ≥ min_sagitta（边缘比中心低多少像素）；
  4) 形状必须"中间高、两边低"（sagitta 为正）。
自检用合成图证明尺子会红会绿：平线（矢高≈0）必须 FAIL，矢高 40 px 的弧必须 PASS。

判据（--decay，空气透视近→远衰减）：
  以地平线为界，远景带取地平线下方地表高度的 2%–12% 行（贴近地平线，避开上方黑天空）、
  近景带取 75%–95% 行、中段带取 45%–65% 行（仅打印）；
  每带先剔除亮度 <20 的像素（天空/黑区），有效像素不足 5% 的带视为无效，
  打印 decay_<band>=skip 并判 FAIL（不伪造 PASS）；
  其余各带取平均亮度与平均饱和度（HSV 口径 (max-min)/max）；
  唯一强判据是去饱和：sat_far ≤ sat_near × 0.8。地形明暗本身不单调，亮度只打印不判定。
  输出 decay_near/decay_mid/decay_far/decay_sat_near/decay_sat_far 与 VERDICT。

判据（--cutoff-check，远裁剪面截断检查）：
  只扫地平线下方（地表侧）3 px：far 裁剪只会切断地表，
  地平线上方是引擎天空黑区（PIE 实测），不能算作裁剪带；
  纯白（各通道 ≥248）与纯黑（各通道 ≤8）的横向连续游程 ≥3 px 判 FAIL；
  输出 cutoff_band_px 与 VERDICT。

退出码：PASS=0，FAIL=1；输入图不存在或无地表=2（不判 PASS）。
"""
import os
import sys
import tempfile

import numpy as np
from PIL import Image


def horizon_points(path, threshold=24, run=6):
    im = Image.open(path).convert("L")
    a = np.asarray(im, dtype=np.float32)
    h, w = a.shape
    ys = np.full(w, -1, dtype=np.int32)
    bright = a > threshold
    for x in range(w):
        col = bright[:, x]
        # 连续 run 行都亮才算地表，躲开零星噪点/接缝
        idx = np.flatnonzero(col[:-run])
        for y in idx:
            if col[y:y + run].all():
                ys[x] = y
                break
    return ys, a


def measure(path, threshold=24):
    ys, gray = horizon_points(path, threshold)
    valid = ys >= 0
    coverage = float(valid.mean())
    if valid.sum() < 10:
        return {"coverage": coverage, "sagitta": 0.0, "sagitta_fit": 0.0,
                "residual": 1e9, "contrast": 0.0, "w": ys.size}
    x = np.flatnonzero(valid).astype(np.float64)
    y = ys[valid].astype(np.float64)
    # 用中间 96% 的列拟合，避开画面最边缘的 UI/暗角
    lo, hi = np.percentile(x, 2), np.percentile(x, 98)
    m = (x >= lo) & (x <= hi)
    xf, yf = x[m], y[m]
    coef = np.polyfit(xf, yf, 2)
    fit = np.polyval(coef, xf)
    residual = float(np.sqrt(np.mean((yf - fit) ** 2)))
    w = ys.size
    y_center = np.polyval(coef, (lo + hi) * 0.5)
    y_edge = 0.5 * (np.polyval(coef, lo) + np.polyval(coef, hi))
    sagitta_fit = float(y_edge - y_center)
    # 不依赖拟合的粗量：左右各 5% 的中位数 vs 中间 5% 的中位数
    edge = np.r_[yf[xf <= lo + (hi - lo) * 0.05], yf[xf >= hi - (hi - lo) * 0.05]]
    center = yf[(xf >= (lo + hi) * 0.5 - (hi - lo) * 0.05) & (xf <= (lo + hi) * 0.5 + (hi - lo) * 0.05)]
    sagitta = float(np.median(edge) - np.median(center)) if edge.size and center.size else 0.0
    sky = gray[:max(1, int(ys[valid].min()) - 10), :].mean() if ys[valid].min() > 10 else 0.0
    ground = gray[int(np.median(y)) + 30:, :].mean()
    return {"coverage": coverage, "sagitta": sagitta, "sagitta_fit": sagitta_fit,
            "residual": residual, "contrast": float(ground - sky), "w": w}


def judge(m, min_sagitta, max_residual):
    ok = (m["coverage"] >= 0.98 and m["residual"] <= max_residual
          and m["sagitta"] >= min_sagitta and m["sagitta"] > 0)
    return ok


def _load_rgb(path):
    return np.asarray(Image.open(path).convert("RGB"), dtype=np.float32)


def _horizon_row(ys):
    valid = ys[ys >= 0]
    if valid.size == 0:
        return None
    return int(np.median(valid))


def _band_rows(horizon_y, height, lo_pct, hi_pct):
    """地平线以下地表高度的 lo_pct–hi_pct 行区间；地表太薄返回 None。"""
    ground = height - horizon_y
    if ground < 20:
        return None
    y0 = horizon_y + int(round(ground * lo_pct))
    y1 = horizon_y + int(round(ground * hi_pct))
    y0 = min(max(y0, horizon_y), height - 1)
    y1 = min(max(y1, y0 + 1), height)
    return y0, y1


def _luma_sat(rgb):
    mx = rgb.max(axis=-1)
    mn = rgb.min(axis=-1)
    luma = 0.299 * rgb[..., 0] + 0.587 * rgb[..., 1] + 0.114 * rgb[..., 2]
    sat = np.where(mx > 0, (mx - mn) / np.maximum(mx, 1.0), 0.0)
    return luma, sat


def _max_true_run(mask):
    """每行最长连续 True 的长度（像素）。"""
    best = 0
    for row in mask:
        flags = np.concatenate(([0], row.astype(np.int8), [0]))
        edges = np.flatnonzero(np.diff(flags))
        if edges.size:
            best = max(best, int((edges[1::2] - edges[0::2]).max()))
    return best


VALID_LUMA_MIN = 20.0
MIN_VALID_FRACTION = 0.05


def _band_stats(luma, sat, band):
    """带内先剔除亮度 < VALID_LUMA_MIN 的像素（天空/黑区）；有效像素不足返回 None。"""
    if band is None:
        return None
    y0, y1 = band
    l = luma[y0:y1]
    mask = l >= VALID_LUMA_MIN
    if mask.size == 0 or float(mask.mean()) < MIN_VALID_FRACTION:
        return None
    return float(l[mask].mean()), float(sat[y0:y1][mask].mean())


def decay_report(path):
    """远带（贴地平线的地表）饱和度相对近带显著下降。亮度只打印不判定。返回 True/False；无地表返回 None。"""
    ys, _ = horizon_points(path)
    horizon_y = _horizon_row(ys)
    if horizon_y is None:
        print("decay: 找不到地平线（无地表），不判 PASS")
        return None
    rgb = _load_rgb(path)
    height = rgb.shape[0]
    # 远带贴近地平线（2%–12%），避免把上方黑天空算进远段
    far = _band_rows(horizon_y, height, 0.02, 0.12)
    mid = _band_rows(horizon_y, height, 0.45, 0.65)
    near = _band_rows(horizon_y, height, 0.75, 0.95)
    if far is None or mid is None or near is None:
        print(f"decay: 地平线以下地表行数不足 horizon_y={horizon_y} height={height}")
        return None
    luma, sat = _luma_sat(rgb)
    stats = {
        "near": _band_stats(luma, sat, near),
        "mid": _band_stats(luma, sat, mid),
        "far": _band_stats(luma, sat, far),
    }
    parts = []
    for name in ("near", "mid", "far"):
        st = stats[name]
        parts.append(f"decay_{name}=" + ("skip" if st is None else f"{st[0]:.1f}"))
    for name in ("near", "far"):
        st = stats[name]
        parts.append(f"decay_sat_{name}=" + ("skip" if st is None else f"{st[1]:.3f}"))
    # 地形明暗本身不单调，亮度只作打印；去饱和才是空气透视的唯一强判据
    ok = (stats["far"] is not None and stats["near"] is not None
          and stats["far"][1] <= stats["near"][1] * 0.8)
    parts.append("VERDICT: " + ("PASS" if ok else "FAIL"))
    print(" ".join(parts))
    return ok


def cutoff_report(path):
    """只扫地平线下方（地表侧）3 px：纯白/纯黑横向连续 ≥3 px 判 FAIL。返回 True/False；无地表返回 None。"""
    ys, _ = horizon_points(path)
    horizon_y = _horizon_row(ys)
    if horizon_y is None:
        print("cutoff: 找不到地平线（无地表），不判 PASS")
        return None
    rgb = _load_rgb(path)
    # far 裁剪只会切断地表；地平线上方是引擎天空黑区，不能算作裁剪带
    y0 = min(horizon_y + 1, rgb.shape[0] - 1)          # 地表侧起：horizon_y + 1
    y1 = min(rgb.shape[0], horizon_y + 1 + 3)          # 地表侧 3 px：[horizon_y+1, horizon_y+3]
    ground = rgb[y0:y1]
    band = 0
    if ground.size:
        pure_white = (ground >= 248).all(axis=-1)
        pure_black = (ground <= 8).all(axis=-1)
        band = max(_max_true_run(pure_white), _max_true_run(pure_black))
    ok = band < 3
    print(f"cutoff_band_px={band} VERDICT: {'PASS' if ok else 'FAIL'}")
    return ok


def _write_rgb(path, arr):
    Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), "RGB").save(path)
    return path


def self_test():
    h, w = 600, 900
    flat = np.zeros((h, w), dtype=np.uint8)
    flat[300:, :] = 200
    flat_path = os.path.join(tempfile.gettempdir(), "planet_horizon_flat.png")
    Image.fromarray(flat, "L").save(flat_path)

    curve = np.zeros((h, w), dtype=np.uint8)
    xs = np.arange(w)
    top = 300 - 40 * (1 - ((xs - w / 2) / (w / 2)) ** 2)   # 中间高、两边低：矢高 40 px
    for x in range(w):
        curve[int(top[x]):, x] = 200
    curve_path = os.path.join(tempfile.gettempdir(), "planet_horizon_curve.png")
    Image.fromarray(curve, "L").save(curve_path)

    m_flat = measure(flat_path)
    m_curve = measure(curve_path)
    ok_flat = judge(m_flat, 20, 3)
    ok_curve = judge(m_curve, 20, 3)
    print(f"self-test flat: sagitta={m_flat['sagitta']:.1f} residual={m_flat['residual']:.2f} -> {'PASS' if ok_flat else 'FAIL'} (期望 FAIL)")
    print(f"self-test curve: sagitta={m_curve['sagitta']:.1f} residual={m_curve['residual']:.2f} -> {'PASS' if ok_curve else 'FAIL'} (期望 PASS)")

    # 空气透视：远带灰、近带饱和（亮度刻意非单调）→ 应 PASS
    hazy = np.zeros((400, 600, 3), dtype=np.float32)
    hazy[:200] = np.array([10.0, 13.0, 17.0])
    bands = [(200, 266, 150.0, 0.05), (266, 333, 190.0, 0.15), (333, 400, 120.0, 0.35)]
    for y0, y1, luma, sat in bands:
        hazy[y0:y1] = luma * np.array([1.0, 1.0 - 0.5 * sat, 1.0 - sat])
    hazy_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_hazy.png"), hazy)
    ok_decay = decay_report(hazy_path)
    ok_hazy_cutoff = cutoff_report(hazy_path)

    # 无空气透视：整块地表同饱和度 → 应 FAIL
    flat_sat = hazy.copy()
    flat_sat[200:] = 150.0 * np.array([1.0, 1.0 - 0.5 * 0.3, 1.0 - 0.3])
    flat_sat_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_flat_sat.png"), flat_sat)
    bad_decay = decay_report(flat_sat_path)

    # 地平线上方整块天空黑区（引擎天空 / 天空盒）不是 far 裁剪带 → 应 PASS
    sky_black = hazy.copy()
    sky_black[0:200] = 0.0
    sky_black_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_sky_black.png"), sky_black)
    ok_sky_cutoff = cutoff_report(sky_black_path)
    ok_sky_decay = decay_report(sky_black_path)

    # 地表大部分是黑区、近带有效像素不足 5% → 该带 skip 并 FAIL（不伪造 PASS）
    mostly_dark = hazy.copy()
    mostly_dark[240:] = 10.0 * np.array([1.0, 0.95, 0.9])
    mostly_dark_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_mostly_dark.png"), mostly_dark)
    bad_dark_decay = decay_report(mostly_dark_path)

    # 地表侧（地平线脚下）3 px 纯白平带 → 应 FAIL
    cutoff = hazy.copy()
    cutoff[201:204] = 255.0
    cutoff_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_cutoff.png"), cutoff)
    bad_cutoff = cutoff_report(cutoff_path)

    print(f"self-test decay: -> {'PASS' if ok_decay else 'FAIL'} (期望 PASS)")
    print(f"self-test decay flat-sat: -> {'PASS' if bad_decay else 'FAIL'} (期望 FAIL)")
    print(f"self-test decay sky-black: -> {'PASS' if ok_sky_decay else 'FAIL'} (期望 PASS)")
    print(f"self-test decay mostly-dark: -> {'PASS' if bad_dark_decay else 'FAIL'} (期望 FAIL)")
    print(f"self-test cutoff clean: -> {'PASS' if ok_hazy_cutoff else 'FAIL'} (期望 PASS)")
    print(f"self-test cutoff sky-black-edge: -> {'PASS' if ok_sky_cutoff else 'FAIL'} (期望 PASS)")
    print(f"self-test cutoff band: -> {'PASS' if bad_cutoff else 'FAIL'} (期望 FAIL)")
    return (not ok_flat) and ok_curve and bool(ok_decay) and bad_decay is False \
        and bool(ok_sky_decay) and bad_dark_decay is False \
        and bool(ok_hazy_cutoff) and bool(ok_sky_cutoff) and bad_cutoff is False


def main():
    args = sys.argv[1:]
    if not args:
        print(__doc__)
        return 2
    if args[0] == "--self-test":
        return 0 if self_test() else 1

    path = args[0]
    want_decay = "--decay" in args
    want_cutoff = "--cutoff-check" in args
    if not os.path.isfile(path):
        print(f"missing_input: {path}")
        return 2

    min_sagitta = 20.0
    max_residual = 3.0
    if "--min-sagitta" in args:
        min_sagitta = float(args[args.index("--min-sagitta") + 1])
    if "--max-residual" in args:
        max_residual = float(args[args.index("--max-residual") + 1])

    results = []
    # 既有行为不变：无新增检查（或显式给了 --min-sagitta）时跑矢高判据
    if (not want_decay and not want_cutoff) or "--min-sagitta" in args:
        m = measure(path)
        ok = judge(m, min_sagitta, max_residual)
        print(f"image={path}")
        print(f"coverage={m['coverage']:.3f} sagitta_px={m['sagitta']:.1f} sagitta_fit_px={m['sagitta_fit']:.1f} "
              f"residual_px={m['residual']:.2f} contrast={m['contrast']:.1f} width={m['w']}")
        print("verdict=" + ("PASS" if ok else "FAIL"))
        print("VERDICT: " + ("PASS" if ok else "FAIL"))
        results.append(ok)

    if want_decay:
        r = decay_report(path)
        if r is None:
            return 2
        results.append(r)

    if want_cutoff:
        r = cutoff_report(path)
        if r is None:
            return 2
        results.append(r)

    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())