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
  把地平线以下的地表按行三等分（远/中/近，远段紧贴地平线），各段取平均亮度与平均饱和度，
  要求远段亮度 ≤ 中段亮度 ≤ 近段亮度，且远段饱和度 < 近段饱和度；
  输出 decay_near/decay_mid/decay_far/decay_sat_near/decay_sat_far 与 VERDICT。

判据（--cutoff-check，远裁剪面截断检查）：
  在地平线以上扫描纯白（各通道 ≥248）与纯黑（各通道 ≤8）像素的连续横向游程，
  最长游程 ≥3 px 视为远裁剪面截断的平带，判 FAIL；输出 cutoff_band_px 与 VERDICT。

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


def _ground_segments(horizon_y, height):
    """地平线以下三等分：返回 [(y0, y1), ...] 由远到近。"""
    ground = height - horizon_y
    if ground < 6:
        return None
    far_end = horizon_y + ground // 3
    mid_end = horizon_y + 2 * ground // 3
    return [(horizon_y, far_end), (far_end, mid_end), (mid_end, height)]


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


def decay_report(path):
    """近→远亮度单调衰减 + 远段饱和度下降。返回 True/False；无地表返回 None。"""
    ys, _ = horizon_points(path)
    horizon_y = _horizon_row(ys)
    if horizon_y is None:
        print("decay: 找不到地平线（无地表），不判 PASS")
        return None
    rgb = _load_rgb(path)
    segs = _ground_segments(horizon_y, rgb.shape[0])
    if segs is None:
        print(f"decay: 地平线以下地表行数不足 horizon_y={horizon_y} height={rgb.shape[0]}")
        return None
    luma, sat = _luma_sat(rgb)
    far_l = float(luma[segs[0][0]:segs[0][1]].mean())
    mid_l = float(luma[segs[1][0]:segs[1][1]].mean())
    near_l = float(luma[segs[2][0]:segs[2][1]].mean())
    far_s = float(sat[segs[0][0]:segs[0][1]].mean())
    near_s = float(sat[segs[2][0]:segs[2][1]].mean())
    ok = far_l <= mid_l <= near_l and far_s < near_s
    print(f"decay_near={near_l:.1f} decay_mid={mid_l:.1f} decay_far={far_l:.1f} "
          f"decay_sat_near={near_s:.3f} decay_sat_far={far_s:.3f} "
          f"VERDICT: {'PASS' if ok else 'FAIL'}")
    return ok


def cutoff_report(path):
    """地平线上方纯白/纯黑连续横向平带 ≥3 px 判 FAIL。返回 True/False；无地表返回 None。"""
    ys, _ = horizon_points(path)
    horizon_y = _horizon_row(ys)
    if horizon_y is None:
        print("cutoff: 找不到地平线（无地表），不判 PASS")
        return None
    rgb = _load_rgb(path)
    above = rgb[:max(1, horizon_y - 1)]
    band = 0
    if above.size:
        pure_white = (above >= 248).all(axis=-1)
        pure_black = (above <= 8).all(axis=-1)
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

    # 空气透视：远段（贴地平线）暗且灰、近段亮且饱和 → 应 PASS
    hazy = np.zeros((400, 600, 3), dtype=np.float32)
    hazy[:200] = np.array([10.0, 13.0, 17.0])
    bands = [(200, 266, 150.0, 0.05), (266, 333, 180.0, 0.15), (333, 400, 210.0, 0.35)]
    for y0, y1, luma, sat in bands:
        hazy[y0:y1] = luma * np.array([1.0, 1.0 - 0.5 * sat, 1.0 - sat])
    hazy_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_hazy.png"), hazy)
    ok_decay = decay_report(hazy_path)
    ok_hazy_cutoff = cutoff_report(hazy_path)

    # 远裁剪面截断：地平线上方插一条 4 px 纯白平带 → 应 FAIL
    cutoff = hazy.copy()
    cutoff[180:184] = 255.0
    cutoff_path = _write_rgb(os.path.join(tempfile.gettempdir(), "planet_horizon_cutoff.png"), cutoff)
    bad_cutoff = cutoff_report(cutoff_path)

    print(f"self-test decay: -> {'PASS' if ok_decay else 'FAIL'} (期望 PASS)")
    print(f"self-test cutoff clean: -> {'PASS' if ok_hazy_cutoff else 'FAIL'} (期望 PASS)")
    print(f"self-test cutoff band: -> {'PASS' if bad_cutoff else 'FAIL'} (期望 FAIL)")
    return (not ok_flat) and ok_curve and bool(ok_decay) and bool(ok_hazy_cutoff) and bad_cutoff is False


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