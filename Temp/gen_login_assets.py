import numpy as np, os, math
from PIL import Image, ImageFilter

OUT = r'C:/Works/GitHubProjects/HundunWorld/Temp/loginbg_assets'
os.makedirs(OUT, exist_ok=True)

# ---------------------------------------------------------------------------
# 1. Base artwork: clean watermark, upscale to 1920x1080
# ---------------------------------------------------------------------------
src = Image.open(r'C:/Works/GitHubProjects/HundunWorld/hundun-login/assets/login-bg.jpg').convert('RGB')
W, H = src.size
arr = np.array(src, dtype=np.float32)

# Watermark region: entire bottom-right patch x 1250..W, y 678..H.
# Synthesize soft misty continuation from surrounding border colours + brush grain.
x0, y0, x1, y1 = 1250, 678, W, H
rw, rh = x1 - x0, y1 - y0
left_col = arr[y0:y1, x0-6:x0].mean(axis=1)           # (rh, 3)
top_row = arr[y0-6:y0, x0:x1].mean(axis=0)            # (rw, 3)
u = np.linspace(0, 1, rw, dtype=np.float32)[None, :, None]
v = np.linspace(0, 1, rh, dtype=np.float32)[:, None, None]
col_l = left_col[:, None, :]
row_t = top_row[None, :, :]
fill = col_l * (1 - u) + row_t * u
# blend toward cooler misty blue in the deep corner
deep = np.array([128, 163, 180], dtype=np.float32)[None, None, :]
wk = (u ** 1.6) * (v ** 1.4) * 0.65
fill = fill * (1 - wk) + deep * wk
# fine paper/brush grain
rng = np.random.default_rng(12)
grain = rng.standard_normal((rh, rw, 1)).astype(np.float32) * 4.0
fill = fill + grain
# feather mask
mask = np.ones((rh, rw), dtype=np.float32)
fw, fh = 52, 42
mask[:, :fw] *= np.linspace(0, 1, fw)[None, :] ** 1.4
mask[:fh, :] *= np.linspace(0, 1, fh)[:, None] ** 1.4
mask = mask * mask * (3 - 2 * mask)
m3 = mask[..., None]
arr[y0:y1, x0:x1] = arr[y0:y1, x0:x1] * (1 - m3) + fill * m3

clean = Image.fromarray(np.clip(arr, 0, 255).astype('uint8'))
# Upscale with Lanczos to 1920x1080, gentle unsharp to keep ink texture crisp.
up = clean.resize((1920, 1080), Image.LANCZOS)
up = up.filter(ImageFilter.UnsharpMask(radius=1.4, percent=45, threshold=2))
up.save(os.path.join(OUT, 'login_bg_ink.png'))
up_crop = up.crop((1920-300, 1080-200, 1920, 1080)).resize((900, 600), Image.LANCZOS)
up_crop.save(r'C:/Works/GitHubProjects/HundunWorld/Temp/login_bg_corner_clean.png')

# ---------------------------------------------------------------------------
# Helpers for periodic cloud textures
# ---------------------------------------------------------------------------
def periodic_noise(W, H, seed, beta=2.2):
    rng = np.random.default_rng(seed)
    noise = rng.standard_normal((H, W)).astype(np.float32)
    F = np.fft.fft2(noise)
    fy = np.fft.fftfreq(H).astype(np.float32)[:, None]
    fx = np.fft.fftfreq(W).astype(np.float32)[None, :]
    f = np.sqrt((fx * W) ** 2 + (fy * H) ** 2)
    f[0, 0] = 1.0
    filt = 1.0 / (f ** beta)
    filt[0, 0] = 0.0
    out = np.real(np.fft.ifft2(F * filt)).astype(np.float32)
    out -= out.min()
    out /= max(out.max(), 1e-6)
    return out

def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0 + 1e-6), 0.0, 1.0)
    return t * t * (3 - 2 * t)

def make_mist(W, H, seed, max_alpha, threshold, softness, waves, top_tint, bot_tint, shade_amt=0.22, edge_fade=0.12):
    n1 = periodic_noise(W, H, seed, beta=2.1)
    n2 = periodic_noise(W, H, seed + 11, beta=1.55)
    n3 = periodic_noise(W, H, seed + 23, beta=2.6)
    v = np.linspace(0, 1, H, dtype=np.float32)[:, None]
    u = np.linspace(0, 1, W, dtype=np.float32)[None, :]
    # wavy vertical warp so cloud bands move in and out of the stripe
    warp = (n3 - 0.5) * 0.55
    vv = np.clip(v + warp * 0.35, 0, 1)
    field = (0.58 * n1 + 0.30 * n2 + 0.12 * n3)
    # stronger contrast in the middle, feathered top/bottom
    band = np.exp(-((vv - 0.52) / 0.34) ** 4)
    edge = smoothstep(0.0, edge_fade, v) * (1.0 - smoothstep(1.0 - edge_fade, 1.0, v))
    f2 = field * (0.45 + 0.55 * band)
    alpha = smoothstep(threshold, threshold + softness, f2) * edge
    # wispy streaks: high-frequency detail modulation
    wisp = periodic_noise(W, H, seed + 37, beta=1.35)
    alpha *= 0.72 + 0.28 * smoothstep(0.25, 0.75, wisp)
    alpha = np.clip(alpha * max_alpha, 0, 1).astype(np.float32)
    # shading: lighter where noise field is high (lit tops), bluish in troughs
    shade = periodic_noise(W, H, seed + 53, beta=2.5)
    light = np.clip(0.55 * shade + 0.45 * (1.0 - vv), 0, 1)
    top = np.array(top_tint, dtype=np.float32)
    bot = np.array(bot_tint, dtype=np.float32)
    rgb = bot[None, None, :] + (top - bot)[None, None, :] * (light[..., None])
    rgb = rgb * (1.0 - shade_amt * 0.4) + (rgb * 0.96) * (shade_amt * 0.4)
    rgba = np.zeros((H, W, 4), dtype=np.float32)
    rgba[..., :3] = np.clip(rgb, 0, 255)
    rgba[..., 3] = alpha * 255.0
    img = Image.fromarray(rgba.astype(np.uint8), 'RGBA')
    # tiny blur to keep textures soft, lightweight
    img = img.filter(ImageFilter.GaussianBlur(0.6))
    return img

mist_a = make_mist(2048, 512, 7, max_alpha=0.62, threshold=0.36, softness=0.30, waves=5,
                   top_tint=(250, 253, 252), bot_tint=(203, 221, 226))
mist_a.save(os.path.join(OUT, 'login_mist_a.png'))

mist_b = make_mist(2048, 448, 29, max_alpha=0.70, threshold=0.30, softness=0.26, waves=3,
                   top_tint=(252, 254, 253), bot_tint=(198, 218, 224), shade_amt=0.3, edge_fade=0.16)
mist_b.save(os.path.join(OUT, 'login_mist_b.png'))

mist_c = make_mist(1536, 320, 53, max_alpha=0.34, threshold=0.42, softness=0.34, waves=2,
                   top_tint=(248, 252, 252), bot_tint=(214, 228, 232), edge_fade=0.22)
mist_c.save(os.path.join(OUT, 'login_mist_c.png'))

# ---------------------------------------------------------------------------
# 2. Soft radial sunlight glow (with tiny dither against banding)
# ---------------------------------------------------------------------------
gw = 512
yy, xx = np.mgrid[0:gw, 0:gw].astype(np.float32)
cx = cy = (gw - 1) / 2.0
r = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2) / (gw * 0.5)
core = np.exp(-(r * 3.4) ** 2)
halo = np.exp(-(r * 1.35) ** 2) * 0.6
fall = np.clip(1.0 - r, 0, 1)
alpha = np.clip((core * 0.85 + halo * 0.45) * fall, 0, 1)
rng = np.random.default_rng(3)
dither = (rng.random((gw, gw)).astype(np.float32) - 0.5) / 255.0
alpha = np.clip(alpha + dither * 0.6, 0, 1)
glow = np.zeros((gw, gw, 4), dtype=np.float32)
glow[..., 0] = 255
glow[..., 1] = 244
glow[..., 2] = 224
glow[..., 3] = alpha * 255
Image.fromarray(glow.astype(np.uint8), 'RGBA').save(os.path.join(OUT, 'login_glow.png'))

# preview mist over mid gray to inspect alpha shapes
for name in ['login_mist_a', 'login_mist_b', 'login_mist_c']:
    im = Image.open(os.path.join(OUT, name + '.png'))
    bg = Image.new('RGBA', im.size, (70, 96, 105, 255))
    bg.alpha_composite(im)
    bg.convert('RGB').resize((im.size[0]//2, im.size[1]//2)).save(os.path.join(OUT, name + '_preview.jpg'), quality=88)
print('assets generated', os.listdir(OUT))
