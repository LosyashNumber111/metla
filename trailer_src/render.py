# -*- coding: utf-8 -*-
"""Metla promo trailer renderer (Windows 7 / Frutiger Aero style).

Rebuilds docs/trailer/trailer.mp4, docs/trailer/poster.jpg and review frames
in trailer_src/frames/. Requires Python 3 + Pillow + numpy and ffmpeg in PATH.

    python render.py            # full render
    python render.py --frames   # only the review frames (fast preview)
"""
import math, os, random, subprocess, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageChops

ROOT = os.path.dirname(os.path.abspath(__file__))
PROJ = os.path.dirname(ROOT)
DOCS = os.path.join(PROJ, "docs")
OUT_DIR = os.path.join(DOCS, "trailer")
FRAMES_DIR = os.path.join(ROOT, "frames")
FONTS = r"C:\Windows\Fonts"

W, H, FPS, DUR = 1280, 720, 30, 36.0
NFR = int(DUR * FPS)
XF = 0.7          # crossfade length
SAMPLES = [2, 5, 9, 14, 19, 24, 29.5, 34]
POSTER_T = 34.0


def font(name, size):
    return ImageFont.truetype(os.path.join(FONTS, name), size)

F_LIGHT = "segoeuil.ttf"
F_REG = "segoeui.ttf"
F_SEMI = "segoeuisl.ttf"
F_BOLD = "segoeuib.ttf"

# ---------------------------------------------------------------- helpers
def clamp(x, a=0.0, b=1.0):
    return a if x < a else b if x > b else x

def ease_out(x):
    x = clamp(x)
    return 1 - (1 - x) ** 3

def smooth(x):
    x = clamp(x)
    return x * x * (3 - 2 * x)

def ramp(t, t0, t1):
    return clamp((t - t0) / (t1 - t0))

def with_alpha(img, a):
    if a >= 0.999:
        return img
    img = img.copy()
    al = np.asarray(img.getchannel("A"), dtype=np.float32) * max(a, 0.0)
    img.putalpha(Image.fromarray(al.astype(np.uint8)))
    return img

def comp(dst, src, x, y, a=1.0):
    """alpha-composite src onto dst at integer pos, clipped, with opacity a."""
    if a <= 0.003:
        return
    x, y = int(round(x)), int(round(y))
    sx0, sy0 = max(0, -x), max(0, -y)
    sx1, sy1 = min(src.width, dst.width - x), min(src.height, dst.height - y)
    if sx1 <= sx0 or sy1 <= sy0:
        return
    s = src.crop((sx0, sy0, sx1, sy1)) if (sx0 or sy0 or sx1 < src.width or sy1 < src.height) else src
    dst.alpha_composite(with_alpha(s, a), (x + sx0, y + sy0))

def rrect_mask(w, h, r, ss=4, inset=0):
    m = Image.new("L", (w * ss, h * ss), 0)
    ImageDraw.Draw(m).rounded_rectangle(
        (inset * ss, inset * ss, (w - inset) * ss - 1, (h - inset) * ss - 1), r * ss, fill=255)
    return m.resize((w, h), Image.LANCZOS)

def vgrad(w, h, stops):
    """vertical RGBA gradient; stops = [(pos, (r,g,b,a)), ...]"""
    ys = np.linspace(0, 1, h)[:, None]
    out = np.zeros((h, 4), np.float32)
    pos = [p for p, _ in stops]
    cols = np.array([c for _, c in stops], np.float32)
    for ch in range(4):
        out[:, ch] = np.interp(ys[:, 0], pos, cols[:, ch])
    arr = np.repeat(out[:, None, :], w, axis=1)
    return Image.fromarray(arr.clip(0, 255).astype(np.uint8), "RGBA")

def masked(img, mask):
    img = img.copy()
    a = np.asarray(img.getchannel("A"), np.float32) * (np.asarray(mask, np.float32) / 255.0)
    img.putalpha(Image.fromarray(a.astype(np.uint8)))
    return img

def shadow_of(mask, blur, alpha, color=(0, 0, 0), pad=40):
    w, h = mask.size
    m = Image.new("L", (w + 2 * pad, h + 2 * pad), 0)
    m.paste(mask, (pad, pad))
    m = m.filter(ImageFilter.GaussianBlur(blur))
    m = m.point(lambda v: int(v * alpha))
    s = Image.new("RGBA", m.size, color + (0,))
    s.putalpha(m)
    return s

def text_layer(txt, fnt, color=(255, 255, 255), glow=None, shadow=None, pad=30):
    """Render text with optional glow (color, radius, strength) / shadow (dx,dy,blur,alpha)."""
    # fixed line box (ascent..descent) so every line of a size shares a baseline
    bbox = fnt.getbbox(txt)
    asc, desc = fnt.getmetrics()
    tw, th = bbox[2] - bbox[0], asc + desc
    w, h = tw + 2 * pad, th + 2 * pad
    m = Image.new("L", (w, h), 0)
    ImageDraw.Draw(m).text((pad - bbox[0], pad), txt, font=fnt, fill=255)
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    if glow:
        gc, gr, gs = glow
        g = m.filter(ImageFilter.GaussianBlur(gr)).point(lambda v: min(255, int(v * gs)))
        gl = Image.new("RGBA", (w, h), gc + (0,)); gl.putalpha(g)
        out.alpha_composite(gl)
    if shadow:
        dx, dy, br, sa = shadow
        g = ImageChops.offset(m, dx, dy).filter(ImageFilter.GaussianBlur(br)).point(lambda v: int(v * sa))
        sl = Image.new("RGBA", (w, h), (0, 20, 45, 0)); sl.putalpha(g)
        out.alpha_composite(sl)
    t = Image.new("RGBA", (w, h), color + (0,)); t.putalpha(m)
    out.alpha_composite(t)
    out.info["pad"] = pad
    out.info["tw"] = tw
    out.info["cap"] = fnt.getbbox("Н")[1]   # distance from line top to cap height
    return out

def wrap(txt, fnt, maxw):
    """greedy wrap, then shrink the width while the line count holds (balanced lines)."""
    base = _wrap(txt, fnt, maxw)
    best, score = base, None
    for w in range(int(maxw), 60, -4):
        cand = _wrap(txt, fnt, w)
        if len(cand) > len(base):
            break
        ls = [fnt.getlength(l) for l in cand]
        sc = max(ls) - min(ls)
        if score is None or sc < score:
            best, score = cand, sc
    return best

def _wrap(txt, fnt, maxw):
    words, lines, cur = txt.split(), [], ""
    for wd in words:
        cand = (cur + " " + wd).strip()
        if fnt.getlength(cand) <= maxw or not cur:
            cur = cand
        else:
            lines.append(cur); cur = wd
    if cur:
        lines.append(cur)
    # avoid a dash starting a line: move it to the previous line
    for i in range(1, len(lines)):
        if lines[i].startswith("— "):
            lines[i - 1] += " —"; lines[i] = lines[i][2:]
    return lines

# ---------------------------------------------------------------- plates
GRADED_DIR = os.path.join(ROOT, "bg", "_graded")
GRADES = {
    # saturated Aero sky: more saturation, a touch of contrast, slight cyan push
    "sky": "eq=saturation=1.25:contrast=1.05:gamma=1.02,colorbalance=bs=0.06:bm=0.03:rm=-0.02",
    # hills: less haze, greener midtones, cleaner (bluer, lighter) sky
    "hills": "eq=saturation=1.2:contrast=1.05:gamma=1.04,colorbalance=gm=0.05:rm=-0.02:rh=-0.04:bh=0.06",
    "grass": "eq=saturation=1.1:contrast=1.03",
}

def graded(src, grade):
    """colour-grade a plate once with ffmpeg (reproducible, cached in bg/_graded)."""
    os.makedirs(GRADED_DIR, exist_ok=True)
    dst = os.path.join(GRADED_DIR, grade + "_" + os.path.basename(src))
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", src, "-vf", GRADES[grade], "-q:v", "1", dst], check=True)
    return dst

def load_plate(path):
    im = Image.open(path).convert("RGB")
    if im.size != (1920, 1080):
        im = im.resize((1920, 1080), Image.LANCZOS)
    return im

def plate_view(img, z, cx, cy):
    """view of a 1920x1080 plate: zoom z (1 = full plate), centre (cx,cy) in plate px."""
    k = W / img.width * z
    hw, hh = W / 2 / k, H / 2 / k
    cx = min(max(cx, hw), img.width - hw)
    cy = min(max(cy, hh), img.height - hh)
    a = 1 / k
    return img.transform((W, H), Image.AFFINE, (a, 0, cx - hw, 0, a, cy - hh), Image.BICUBIC)

def kb(img, tau, dur, z0, z1, c0, c1):
    p = smooth(clamp((tau + XF) / (dur + 2 * XF)))
    p = 0.5 * p + 0.5 * clamp((tau + XF) / (dur + 2 * XF))   # near-linear, soft ends
    z = z0 + (z1 - z0) * p
    cx = c0[0] + (c1[0] - c0[0]) * p
    cy = c0[1] + (c1[1] - c0[1]) * p
    return plate_view(img, z, cx, cy)

def blur_bg(bg):
    return bg.resize((W // 4, H // 4), Image.BILINEAR).filter(
        ImageFilter.GaussianBlur(3)).resize((W, H), Image.BICUBIC)

# ---------------------------------------------------------------- sprites
def make_bubble(size, rim_w=0.28, rim_a=0.6):
    """bubble sprite rendered directly at its display size (no stamped look)."""
    ss = 4
    S = size * ss
    y, x = np.mgrid[0:S, 0:S].astype(np.float32)
    c = (S - 1) / 2
    r = np.hypot(x - c, y - c) / (S / 2 * 0.96)
    edge = np.clip((1.0 - r) * S * 0.08, 0, 1)                       # AA edge
    rim = np.clip((r - (1 - rim_w)) / rim_w, 0, 1) ** 2.0
    a = (0.04 + rim_a * rim) * edge
    # small specular dot (upper-left, r ~ 15% of the bubble) + faint bounce light
    hx, hy = c - S * 0.20, c - S * 0.20
    hr = np.hypot(x - hx, y - hy) / (S * 0.15)
    a = a + 0.9 * np.clip(1 - hr, 0, 1) ** 1.2 * edge
    bx, by = c + S * 0.18, c + S * 0.24
    br = np.hypot(x - bx, (y - by) / 0.55) / (S * 0.14)
    a = a + 0.18 * np.clip(1 - br, 0, 1) ** 2 * edge
    a = np.clip(a, 0, 1)
    size = S
    rgb = np.zeros((size, size, 3), np.float32)
    rgb[..., 0] = 225 + 30 * (1 - r).clip(0, 1)
    rgb[..., 1] = 242 + 10 * (1 - r).clip(0, 1)
    rgb[..., 2] = 255
    arr = np.dstack([rgb, a * 255]).clip(0, 255).astype(np.uint8)
    return Image.fromarray(arr, "RGBA").resize((size // ss, size // ss), Image.LANCZOS)

class Sun:
    """Frutiger-Aero sun: white core + warm halo + faint ghosts + thin streak, screen-blended."""
    def __init__(self):
        self.y, self.x = np.mgrid[0:H, 0:W].astype(np.float32)

    def light(self, sx, sy):
        x, y = self.x, self.y
        d = np.hypot(x - sx, y - sy)
        inv = np.ones((H, W, 3), np.float32)          # running product of (1 - light), i.e. screen
        def add(a, col):
            for ch in range(3):
                inv[..., ch] *= 1 - a * (col[ch] / 255.0)
        core = np.clip((48 - d) / 16, 0, 1)                          # r = 40 core, soft edge
        add(core, (255, 255, 255))
        halo = 0.55 * np.clip(1 - d / 320.0, 0, 1) ** 2               # radial falloff to r = 320
        add(halo, (255, 250, 225))
        # thin anamorphic streak (2-3 px tall, blurred) through the sun
        streak = 0.15 * np.exp(-((y - sy) / 3.0) ** 2) * np.exp(-((x - sx) / 380.0) ** 2)
        add(streak, (235, 248, 255))
        # ghost discs along the line sun -> frame centre
        vx, vy = W / 2 - sx, H / 2 - sy
        for f, rad, al, col in [(0.62, 18, 0.10, (205, 245, 255)), (0.95, 30, 0.07, (210, 255, 225)),
                                (1.35, 60, 0.06, (200, 238, 255)), (1.62, 22, 0.08, (215, 255, 235))]:
            gx, gy = sx + vx * f, sy + vy * f
            dd = np.hypot(x - gx, y - gy)
            ga = al * np.clip((rad - dd) / 2.5, 0, 1) * (0.75 + 0.25 * np.clip(dd / rad, 0, 1))
            add(ga, col)
        return inv

    def apply(self, fr, sx, sy, k=1.0):
        inv = self.light(sx, sy)
        if k < 1:
            inv = 1 - (1 - inv) * k
        rgb = np.asarray(fr.convert("RGB"), np.float32)
        out = 255 - (255 - rgb) * inv
        res = Image.fromarray(out.clip(0, 255).astype(np.uint8), "RGB").convert("RGBA")
        fr.paste(res)

# text/icon stack exclusion zone for bubbles (feathered)
EXCL = (380, 90, 900, 600)

class Bubbles:
    def __init__(self, seed, n):
        rnd = random.Random(seed)
        self.items = []
        for i in range(n):
            # spawn only at the sides, away from the centred text stack
            x = rnd.uniform(70, 290) if i % 2 == 0 else rnd.uniform(990, 1210)
            s = int(rnd.uniform(14, 40))
            self.items.append(dict(
                x=x, y0=rnd.uniform(H * 0.35, H * 1.25), s=s, v=rnd.uniform(16, 32),
                ph=rnd.uniform(0, 6.28), wob=rnd.uniform(4, 9), a=rnd.uniform(0.5, 0.8),
                spr=make_bubble(s, rim_w=rnd.uniform(0.16, 0.36), rim_a=rnd.uniform(0.4, 0.7))))

    def draw(self, fr, t, alpha=1.0):
        x0, y0, x1, y1 = EXCL
        for b in self.items:
            y = b["y0"] - b["v"] * t
            span = H + 120
            y = ((y + 60) % span) - 60
            x = b["x"] + b["wob"] * math.sin(t * 0.9 + b["ph"])
            # fade near the top so bubbles dissolve rather than exit
            fa = clamp((y + 20) / 220.0)
            # exclusion rectangle around text (30 px feather)
            dx = max(x0 - x, 0, x - x1); dy = max(y0 - y, 0, y - y1)
            fa *= clamp(max(dx, dy) / 30.0)
            comp(fr, b["spr"], x - b["s"] / 2, y - b["s"] / 2, b["a"] * fa * alpha)

# ---------------------------------------------------------------- Aero window
def load_icon():
    """the app's own icon: use the 256 px frame of src/metla.ico (crisp), else docs/img/icon.png."""
    ico = os.path.join(PROJ, "src", "metla.ico")
    try:
        im = Image.open(ico)
        if (256, 256) in im.info.get("sizes", ()):
            im.size = (256, 256)
        im.load()
        return im.convert("RGBA")
    except Exception:
        return Image.open(os.path.join(DOCS, "img", "icon.png")).convert("RGBA")

ICON = load_icon()

# reflection parameters
REFL_GAP, REFL_FADE, REFL_A, REFL_BLUR = 6, 80, 0.22, 2.5          # windows
ICON_REFL_GAP, ICON_REFL_K, ICON_REFL_A = 14, 0.45, 0.25          # icon

def caption_button(w, h, kind):
    ss = 4
    m = rrect_mask(w, h, 3, ss)
    if kind == "close":
        g = vgrad(w, h, [(0, (232, 160, 140, 255)), (0.48, (208, 92, 72, 255)),
                         (0.5, (190, 52, 34, 255)), (1, (226, 120, 80, 255))])
    else:
        g = vgrad(w, h, [(0, (225, 238, 250, 200)), (0.48, (190, 214, 236, 170)),
                         (0.5, (150, 184, 214, 160)), (1, (190, 220, 245, 190))])
    b = masked(g, m)
    d = ImageDraw.Draw(b)
    d.rounded_rectangle((0, 0, w - 1, h - 1), 3, outline=(40, 55, 75, 190))
    d.rounded_rectangle((1, 1, w - 2, h - 2), 2, outline=(255, 255, 255, 90))
    # glyph drawn at 4x for smooth edges
    G = Image.new("RGBA", (w * ss, h * ss), (0, 0, 0, 0))
    gd = ImageDraw.Draw(G)
    cx, cy = w * ss / 2, h * ss / 2
    def line(p, wd):
        gd.line(p, fill=(30, 40, 60, 220), width=wd + 6)
    def wline(p, wd):
        gd.line(p, fill=(255, 255, 255, 255), width=wd)
    if kind == "close":
        s = 4.2 * ss
        for f in (line, wline):
            f([(cx - s, cy - s * 0.8), (cx + s, cy + s * 0.8)], 8)
            f([(cx - s, cy + s * 0.8), (cx + s, cy - s * 0.8)], 8)
    elif kind == "min":
        for f in (line, wline):
            f([(cx - 4 * ss, cy + 3 * ss), (cx + 4 * ss, cy + 3 * ss)], 9)
    else:
        gd.rectangle((cx - 5 * ss, cy - 4 * ss, cx + 5 * ss, cy + 4 * ss), outline=(30, 40, 60, 220), width=14)
        gd.rectangle((cx - 5 * ss + 3, cy - 4 * ss + 3, cx + 5 * ss - 3, cy + 4 * ss - 3), outline=(255, 255, 255, 255), width=8)
    b.alpha_composite(G.resize((w, h), Image.LANCZOS))
    return b

def build_window(shot_path, refl_k=1.0):
    """Returns dict of layers in a common local coordinate system (screenshot at native 1:1 size)."""
    shot = Image.open(shot_path).convert("RGBA")
    cw, ch = shot.size
    B, TB, R = 8, 30, 8
    ww, wh = cw + 2 * B, ch + TB + B
    mask = rrect_mask(ww, wh, R)
    # glass tint + gloss
    glass = vgrad(ww, wh, [(0, (205, 228, 250, 150)), (TB / wh, (150, 192, 228, 120)),
                           (1, (130, 178, 220, 140))])
    gloss = vgrad(ww, TB, [(0, (255, 255, 255, 120)), (0.55, (255, 255, 255, 40)), (1, (255, 255, 255, 10))])
    glass.alpha_composite(gloss, (0, 0))
    # faint diagonal streaks typical for Aero glass
    st = Image.new("L", (ww, wh), 0)
    sd = ImageDraw.Draw(st)
    for x0, wd, al in [(int(ww * 0.18), 46, 34), (int(ww * 0.24), 14, 28), (int(ww * 0.63), 70, 24), (int(ww * 0.72), 18, 22)]:
        sd.polygon([(x0, 0), (x0 + wd, 0), (x0 + wd - wh * 0.45, wh), (x0 - wh * 0.45, wh)], fill=al)
    st = st.filter(ImageFilter.GaussianBlur(6))
    sl = Image.new("RGBA", (ww, wh), (255, 255, 255, 0)); sl.putalpha(st)
    glass.alpha_composite(sl)
    win = masked(glass, mask)
    # client area
    win.alpha_composite(shot, (B, TB))
    d = ImageDraw.Draw(win)
    d.rectangle((B - 1, TB - 1, B + cw, TB + ch), outline=(45, 65, 90, 170))
    # title bar: icon + title with white glow (as Win7 does on glass)
    ic = ICON.resize((18, 18), Image.LANCZOS)
    win.alpha_composite(ic, (B + 4, 6))
    tl = text_layer("Метла", font(F_REG, 13), color=(20, 25, 35), glow=((255, 255, 255), 5, 3.0), pad=10)
    win.alpha_composite(tl, (B + 28 - 10, 10 - 10 - tl.info["cap"]))
    # caption buttons hanging from the top edge
    bx = ww - B - 2
    for kind, bw in (("close", 43), ("max", 26), ("min", 26)):
        bx -= bw
        win.alpha_composite(caption_button(bw, 18, kind), (bx, 1))
        bx -= 0 if kind != "close" else 1
    # outlines
    ol = Image.new("RGBA", (ww, wh), (0, 0, 0, 0))
    od = ImageDraw.Draw(ol)
    od.rounded_rectangle((0, 0, ww - 1, wh - 1), R, outline=(20, 30, 45, 200), width=1)
    od.rounded_rectangle((1, 1, ww - 2, wh - 2), R - 1, outline=(255, 255, 255, 110), width=1)
    win.alpha_composite(ol)
    win = masked(win, mask)
    # shadow, reflection
    pad = 50
    lw, lh = ww + 2 * pad, wh + 2 * pad + 140
    L_shadow = Image.new("RGBA", (lw, lh), (0, 0, 0, 0))
    sh = shadow_of(mask, 16, 0.50, (5, 20, 40), pad=pad)
    L_shadow.alpha_composite(sh, (0, 10))
    L_mask = Image.new("L", (lw, lh), 0); L_mask.paste(mask, (pad, pad))
    L_win = Image.new("RGBA", (lw, lh), (0, 0, 0, 0)); L_win.alpha_composite(win, (pad, pad))
    # reflection: 6 px gap, blurred so mirrored text is not legible, linear fade over 80 px
    rh = REFL_FADE
    refl = win.transpose(Image.FLIP_TOP_BOTTOM).crop((0, 0, ww, rh + 12))
    refl = refl.filter(ImageFilter.GaussianBlur(REFL_BLUR)).crop((0, 0, ww, rh))
    fade = vgrad(ww, rh, [(0, (0, 0, 0, int(255 * REFL_A * refl_k))), (1, (0, 0, 0, 0))]).getchannel("A")
    refl = masked(refl, fade)
    L_refl = Image.new("RGBA", (lw, lh), (0, 0, 0, 0)); L_refl.alpha_composite(refl, (pad, pad + wh + REFL_GAP))
    return dict(shadow=L_shadow, mask=L_mask, win=L_win, refl=L_refl, pad=pad, ww=ww, wh=wh)

def affine_into(layer, x, y, s, mode="RGBA"):
    """place local layer so its (0,0) lands at (x,y) with scale s, output frame size."""
    a = 1 / s
    return layer.transform((W, H), Image.AFFINE, (a, 0, -x * a, 0, a, -y * a), Image.BICUBIC)

def draw_window(fr, bg_blur, L, x, y, s, a):
    if a <= 0.003:
        return
    sh = affine_into(L["shadow"], x, y, s)
    fr.alpha_composite(with_alpha(sh, a))
    m = affine_into(L["mask"], x, y, s)
    if a < 1:
        m = m.point(lambda v: int(v * a))
    fr.paste(bg_blur, (0, 0), m)
    fr.alpha_composite(with_alpha(affine_into(L["refl"], x, y, s), a))
    fr.alpha_composite(with_alpha(affine_into(L["win"], x, y, s), a))

# ---------------------------------------------------------------- caption panel
CAP_W = 400          # caption panel width
CAP_TINT = (28, 70, 120, int(255 * 0.45))

def build_caption(title, detail, width):
    pad_x, pad_y = 26, 22
    ft, fd = font(F_LIGHT, 44), font(F_REG, 22)
    inner = width - 2 * pad_x
    tl = wrap(title, ft, inner)
    dl = wrap(detail, fd, inner)
    t_layers = [text_layer(s, ft, shadow=(0, 1, 3, 0.55)) for s in tl]
    d_layers = [text_layer(s, fd, color=(236, 246, 255), shadow=(0, 1, 2, 0.55)) for s in dl]
    tlh, dlh = 54, round(22 * 1.25)
    h = pad_y + len(tl) * tlh + 12 + len(dl) * dlh + pad_y + 4
    return dict(t=t_layers, d=d_layers, w=width, h=h, px=pad_x, py=pad_y, tlh=tlh, dlh=dlh, nt=len(tl))

def glass_overlay(w, h):
    """gloss + strokes of the caption glass (the tinted blurred plate is added per frame)."""
    R = 8
    m = rrect_mask(w, h, R)
    g = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    # gloss: white 0.28 at the top -> 0 at 45 % of the height, with a ~10 px feathered edge
    e = 0.45 * h
    f = 5.0 / h
    gloss = vgrad(w, h, [(0, (255, 255, 255, int(255 * 0.28))), (0.45 - f, (255, 255, 255, int(255 * 0.10))),
                         (0.45 + f, (255, 255, 255, 0)), (1, (255, 255, 255, 0))])
    g.alpha_composite(gloss)
    g = masked(g, m)
    ss = 4
    ol = Image.new("RGBA", (w * ss, h * ss), (0, 0, 0, 0))
    od = ImageDraw.Draw(ol)
    od.rounded_rectangle((0, 0, w * ss - 1, h * ss - 1), R * ss, outline=(10, 25, 45, int(255 * 0.6)), width=ss)
    od.rounded_rectangle((ss, ss, (w - 1) * ss - 1, (h - 1) * ss - 1), (R - 1) * ss,
                         outline=(255, 255, 255, int(255 * 0.45)), width=ss)
    g.alpha_composite(ol.resize((w, h), Image.LANCZOS))
    return g, m

def draw_caption(fr, C, x, y, tau):
    """frosted caption: blur of whatever is underneath (plate or window) + fixed tint + gloss.
    Panel and text start after the beat crossfade has finished."""
    pa = ease_out(ramp(tau, 0.7, 1.3))
    if pa <= 0:
        return
    w, h = C["w"], C["h"]
    if "overlay" not in C:
        C["overlay"], C["pmask"] = glass_overlay(w, h)
        C["shadow"] = shadow_of(C["pmask"], 10, 0.30, (5, 20, 40), pad=30)
        C["tint"] = Image.new("RGBA", (w, h), CAP_TINT)
    px, y = int(round(x - 20 * (1 - pa))), int(round(y))
    comp(fr, C["shadow"], px - 30, y - 30 + 6, pa)
    M = 36
    reg = fr.crop((px - M, y - M, px + w + M, y + h + M)).convert("RGB").filter(ImageFilter.GaussianBlur(12))
    plate = reg.crop((M, M, M + w, M + h)).convert("RGBA")
    plate.alpha_composite(C["tint"])
    fr.paste(plate, (px, y), C["pmask"].point(lambda v: int(v * pa)))
    comp(fr, C["overlay"], px, y, pa)
    ty = y + C["py"]
    for i, L in enumerate(C["t"]):
        k = ease_out(ramp(tau, 0.85 + 0.08 * i, 1.55 + 0.08 * i))
        comp(fr, L, px + C["px"] - L.info["pad"], ty + i * C["tlh"] - L.info["pad"] - L.info["cap"] + 18 * (1 - k), k)
    dy0 = ty + C["nt"] * C["tlh"] + 12
    for i, L in enumerate(C["d"]):
        k = ease_out(ramp(tau, 1.05 + 0.07 * i, 1.75 + 0.07 * i))
        comp(fr, L, px + C["px"] - L.info["pad"], dy0 + i * C["dlh"] - L.info["pad"] - L.info["cap"] + 16 * (1 - k), k)

# ---------------------------------------------------------------- icon block
def build_icon(size):
    """icon + drop shadow + soft blurred reflection (14 px gap, fade over 45 % of the height)."""
    ic = ICON.resize((size, size), Image.LANCZOS)
    a = ic.getchannel("A")
    sh = shadow_of(a, 12, 0.45, (5, 25, 55), pad=40)
    refl_h = int(size * ICON_REFL_K)
    refl = ic.transpose(Image.FLIP_TOP_BOTTOM)
    rp = Image.new("RGBA", (size + 20, refl_h + 20), (0, 0, 0, 0)); rp.alpha_composite(refl.crop((0, 0, size, refl_h + 10)), (10, 10))
    refl = rp.filter(ImageFilter.GaussianBlur(2.5)).crop((10, 10, 10 + size, 10 + refl_h))
    fade = vgrad(size, refl_h, [(0, (0, 0, 0, int(255 * ICON_REFL_A))), (1, (0, 0, 0, 0))]).getchannel("A")
    refl = masked(refl, fade)
    pad = 40
    L = Image.new("RGBA", (size + 2 * pad, size + 2 * pad + refl_h + ICON_REFL_GAP), (0, 0, 0, 0))
    L.alpha_composite(sh, (0, 10))
    L.alpha_composite(refl, (pad, pad + size + ICON_REFL_GAP))
    L.alpha_composite(ic, (pad, pad))
    return dict(L=L, pad=pad, size=size)

def draw_icon(fr, I, cx, top, s, a):
    """draw icon block so the icon's top-centre lands at (cx, top), scaled by s about the icon centre."""
    if a <= 0.003:
        return
    pad, size = I["pad"], I["size"]
    icy = top + size / 2
    x = cx - (pad + size / 2) * s
    y = icy - (pad + size / 2) * s
    fr.alpha_composite(with_alpha(affine_into(I["L"], x, y, s), a))

def center_text(fr, L, cx, top, a, dy=0):
    comp(fr, L, cx - L.width / 2, top - L.info["pad"] - L.info["cap"] + dy, a)

# ---------------------------------------------------------------- green button
def build_button(label, w=232, h=58):
    ss = 4
    m = rrect_mask(w, h, 7, ss)
    g = vgrad(w, h, [(0, (150, 222, 96, 255)), (0.49, (96, 186, 46, 255)),
                     (0.5, (62, 150, 24, 255)), (1, (110, 200, 56, 255))])
    gloss = vgrad(w - 6, int(h * 0.46), [(0, (255, 255, 255, 140)), (1, (255, 255, 255, 30))])
    gm = rrect_mask(w - 6, int(h * 0.46), 5, ss)
    g.alpha_composite(masked(gloss, gm), (3, 3))
    # warm bottom glow (Aero buttons light from below)
    y, x = np.mgrid[0:h, 0:w].astype(np.float32)
    gl = np.exp(-(((x - w / 2) / (w * 0.38)) ** 2 + ((y - h) / (h * 0.45)) ** 2)) * 120
    glow = Image.fromarray(np.dstack([np.full((h, w), 210), np.full((h, w), 255), np.full((h, w), 150), gl]).astype(np.uint8), "RGBA")
    g.alpha_composite(glow)
    b = masked(g, m)
    ol = Image.new("RGBA", (w * ss, h * ss), (0, 0, 0, 0))
    od = ImageDraw.Draw(ol)
    od.rounded_rectangle((0, 0, w * ss - 1, h * ss - 1), 7 * ss, outline=(30, 90, 10, 255), width=ss)
    od.rounded_rectangle((ss, ss, (w - 1) * ss - 1, (h - 1) * ss - 1), 6 * ss, outline=(230, 255, 210, 120), width=ss)
    b.alpha_composite(ol.resize((w, h), Image.LANCZOS))
    tl = text_layer(label, font(F_REG, 27), shadow=(0, 1, 2, 0.85), pad=20)
    b.alpha_composite(tl, (int(w / 2 - tl.width / 2), int(h / 2 - 20 - tl.info["cap"] - (font(F_REG, 27).getbbox("Н")[3] - tl.info["cap"]) / 2)))
    pad = 30
    L = Image.new("RGBA", (w + 2 * pad, h + 2 * pad + 8), (0, 0, 0, 0))
    L.alpha_composite(shadow_of(m, 8, 0.40, (10, 40, 10), pad=pad), (0, 6))
    L.alpha_composite(b, (pad, pad))
    return L

# ---------------------------------------------------------------- scenes
class Scene:
    def __init__(self, start, end):
        self.start, self.end = start, end
        self.dur = end - start

TITLE_GLOW = ((120, 190, 255), 18, 2.0)
TITLE_SHADOW = (0, 2, 6, 0.35)
SUB_GLOW = ((20, 70, 140), 10, 1.8)
SUB_SHADOW = (0, 1, 3, 0.5)

def vignette():
    """gentle darkening toward the text stack for legibility of white type."""
    y, x = np.mgrid[0:H, 0:W].astype(np.float32)
    d = np.hypot((x - W / 2) / (W * 0.42), (y - H * 0.62) / (H * 0.36))
    a = np.clip(1 - d, 0, 1) ** 1.5 * 70
    return Image.fromarray(np.dstack([np.full((H, W), 30), np.full((H, W), 80),
                                      np.full((H, W), 150), a]).astype(np.uint8), "RGBA")

# Aero sky gradient: RGB(0,90,200) @ 0.15 at the top, transparent from mid-frame down
SKY_GRAD = None
def sky_grad():
    global SKY_GRAD
    if SKY_GRAD is None:
        SKY_GRAD = vgrad(W, H, [(0, (0, 90, 200, int(255 * 0.15))), (0.5, (0, 90, 200, 0)), (1, (0, 90, 200, 0))])
    return SKY_GRAD

class TitleScene(Scene):
    def __init__(self, start, end):
        super().__init__(start, end)
        self.plate = load_plate(graded(os.path.join(ROOT, "bg", "sky.jpg"), "sky"))
        self.sun = Sun()
        self.bub = Bubbles(7, 7)
        self.icon = build_icon(160)                 # 256 px source -> 160 px, never upscaled
        self.title = text_layer("Метла", font(F_LIGHT, 96), glow=TITLE_GLOW, shadow=TITLE_SHADOW, pad=56)
        self.sub = text_layer("Уборка и защита диска для Windows", font(F_REG, 30),
                              glow=SUB_GLOW, shadow=SUB_SHADOW, pad=36)
        self.vign = vignette()

    def render(self, tau):
        bg = kb(self.plate, tau, self.dur, 1.22, 1.32, (1130, 400), (1150, 420))
        fr = bg.convert("RGBA")
        fr.alpha_composite(sky_grad())
        fr.alpha_composite(self.vign)
        # sun drifts ~18 px over the beat
        p = clamp((tau + XF) / (self.dur + 2 * XF))
        self.sun.apply(fr, 150 + 16 * p, 110 + 7 * p, 0.94 + 0.06 * math.sin(tau * 1.3))
        self.bub.draw(fr, tau + 3.0)
        k = ease_out(ramp(tau, 0.3, 1.6))
        draw_icon(fr, self.icon, W / 2, 104, 0.9 + 0.1 * k, k)
        k = ease_out(ramp(tau, 1.2, 2.1))
        center_text(fr, self.title, W / 2, 384, k, 20 * (1 - k))
        k = ease_out(ramp(tau, 1.8, 2.7))
        center_text(fr, self.sub, W / 2, 500, k, 18 * (1 - k))
        return fr

# window layout: base scale (window ~948 px wide, left edge at x=300), zoom ends at 1:1 (never upscaled)
WIN_S0 = 0.846
WIN_X0, WIN_Y0 = 300, 56

class ShotScene(Scene):
    def __init__(self, start, end, shot, plate, kbp, title, detail, target=None, refl_k=1.0):
        """target: window top-left (x, y) in frame px at the end of the push-in (scale 1.0)."""
        super().__init__(start, end)
        self.plate = load_plate(plate)
        self.kbp = kbp
        self.target = target
        self.L = build_window(os.path.join(DOCS, "img", shot), refl_k)
        self.C = build_caption(title, detail, CAP_W)

    def render(self, tau):
        bg = kb(self.plate, tau, self.dur, *self.kbp)
        bgb = blur_bg(bg)
        fr = bg.convert("RGBA")
        L = self.L
        ka = ease_out(ramp(tau, -0.2, 0.9))
        ww, wh, pad = L["ww"], L["wh"], L["pad"]
        # very slow drift for the first half
        q = clamp((tau + 0.3) / (self.dur + 0.6))
        s = WIN_S0 * (0.985 + 0.03 * q)
        wx = WIN_X0 + 36 * (1 - ka) - (s - WIN_S0) * ww / 2
        wy = WIN_Y0 - (s - WIN_S0) * wh / 2
        # second half: slow Ken Burns push-in onto the key area, ending at 1:1
        if self.target:
            p = smooth(ramp(tau, 2.3, self.dur - 0.1))
            s = s + (1.0 - s) * p
            wx = wx + (self.target[0] - wx) * p
            wy = wy + (self.target[1] - wy) * p
        draw_window(fr, bgb, L, wx - pad * s, wy - pad * s, s, ka)
        # caption overlaps the window's lower-left corner
        draw_caption(fr, self.C, 64, 640 - self.C["h"], tau)
        return fr

class EndScene(Scene):
    def __init__(self, start, end):
        super().__init__(start, end)
        self.plate = load_plate(graded(os.path.join(ROOT, "bg", "grass.jpg"), "grass"))
        self.bub = Bubbles(21, 6)
        self.icon = build_icon(120)
        self.title = text_layer("Метла", font(F_LIGHT, 84), glow=TITLE_GLOW, shadow=TITLE_SHADOW, pad=56)
        self.free = text_layer("Бесплатно", font(F_REG, 30), glow=SUB_GLOW, shadow=SUB_SHADOW, pad=36)
        self.btn = build_button("Скачать")
        self.url = text_layer("metla-cleaners.web.app", font(F_REG, 24), glow=SUB_GLOW, shadow=SUB_SHADOW, pad=36)
        self.vign = vignette()

    def render(self, tau):
        # sky + grass plate (horizon ~65 %), slow pull-out instead of a push-in, no sun
        bg = kb(self.plate, tau, self.dur, 1.34, 1.22, (880, 500), (880, 500))
        fr = bg.convert("RGBA")
        fr.alpha_composite(sky_grad())
        fr.alpha_composite(self.vign)
        self.bub.draw(fr, tau + 8.0, 0.8)
        k = ease_out(ramp(tau, 0.4, 1.4))
        draw_icon(fr, self.icon, W / 2, 70, 0.92 + 0.08 * k, k)
        k = ease_out(ramp(tau, 0.6, 1.4))
        center_text(fr, self.title, W / 2, 298, k, 18 * (1 - k))
        k = ease_out(ramp(tau, 0.85, 1.65))
        center_text(fr, self.free, W / 2, 404, k, 16 * (1 - k))
        k = ease_out(ramp(tau, 1.1, 1.9))
        b = self.btn
        comp(fr, b, W / 2 - b.width / 2, 466 - 30 + 16 * (1 - k), k)
        k = ease_out(ramp(tau, 1.35, 2.15))
        center_text(fr, self.url, W / 2, 572, k, 14 * (1 - k))
        return fr

# ---------------------------------------------------------------- timeline
def build_scenes():
    BG = os.path.join(ROOT, "bg")
    WALL = os.path.join(DOCS, "wall")
    return [
        TitleScene(0, 6),
        ShotScene(6, 11.5, "clean.png", os.path.join(BG, "grass.jpg"),
                  (1.05, 1.13, (900, 560), (1010, 590)),
                  "Очистка", "Кэши, временные файлы, остатки установщиков — больше 40 категорий",
                  target=(442, 20)),                       # category list
        ShotScene(11.5, 17, "analyze.png", os.path.join(BG, "water.jpg"),
                  (1.12, 1.04, (1000, 520), (920, 560)),
                  "Анализ диска", "Что занимает место, дубликаты, старые файлы",
                  target=(470, 14)),                       # size bars
        ShotScene(17, 22.5, "programs.png", graded(os.path.join(WALL, "hills.jpg"), "hills"),
                  (1.04, 1.12, (900, 560), (1000, 600)),
                  "Программы", "Что вы не запускали месяцами и сколько оно весит",
                  target=(470, 14)),                       # "Дней" column
        ShotScene(22.5, 28, "protect.png", graded(os.path.join(BG, "sky.jpg"), "sky"),
                  (1.10, 1.02, (700, 420), (820, 520)),
                  "Защита", "Проверка движком Защитника Windows, автозагрузка, карантин",
                  target=(96, 30), refl_k=0.6),           # toolbar + Defender status
        ShotScene(28, 31, "clean-en.png", os.path.join(WALL, "extra.jpg"),
                  (1.06, 1.12, (980, 560), (940, 600)),
                  "Русский и English", "Интерфейс на двух языках"),
        EndScene(31, 36),
    ]

END_COLOR = (236, 245, 255)

def render_frame(scenes, t):
    act = [s for s in scenes if s.start - XF / 2 <= t < s.end + XF / 2]
    if len(act) == 1 or not act:
        s = act[0] if act else scenes[-1]
        img = s.render(t - s.start).convert("RGB")
    else:
        a, b = act[0], act[1]
        mix = smooth((t - (b.start - XF / 2)) / XF)
        img = Image.blend(a.render(t - a.start).convert("RGB"), b.render(t - b.start).convert("RGB"), mix)
    fo = smooth(ramp(t, DUR - 1.1, DUR - 0.05))
    if fo > 0:
        img = Image.blend(img, Image.new("RGB", (W, H), END_COLOR), fo)
    fi = 1 - smooth(ramp(t, 0.0, 0.6))     # soft fade-in from the same light colour
    if fi > 0:
        img = Image.blend(img, Image.new("RGB", (W, H), END_COLOR), fi)
    return img

def main():
    only_frames = "--frames" in sys.argv
    os.makedirs(OUT_DIR, exist_ok=True)
    os.makedirs(FRAMES_DIR, exist_ok=True)
    scenes = build_scenes()
    sample_idx = {int(round(t * FPS)): t for t in SAMPLES}
    names = {}
    for i, t in enumerate(SAMPLES):
        names[int(round(t * FPS))] = os.path.join(FRAMES_DIR, "f%02d.png" % (i + 1))
    poster_idx = int(round(POSTER_T * FPS))
    if only_frames:
        for idx, path in names.items():
            render_frame(scenes, idx / FPS).save(path)
            print("saved", path)
        return
    mp4 = os.path.join(OUT_DIR, "trailer.mp4")
    music = os.path.join(ROOT, "music.m4a")
    cmd = ["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "%dx%d" % (W, H),
           "-r", str(FPS), "-i", "-", "-i", music, "-map", "0:v", "-map", "1:a",
           "-c:v", "libx264", "-preset", "slow", "-crf", os.environ.get("CRF", "24"), "-pix_fmt", "yuv420p",
           "-profile:v", "high", "-c:a", "aac", "-b:a", "160k", "-t", str(DUR),
           "-movflags", "+faststart", mp4]
    p = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    for i in range(NFR):
        img = render_frame(scenes, i / FPS)
        if i in names:
            img.save(names[i])
        if i == poster_idx:
            img.save(os.path.join(OUT_DIR, "poster.jpg"), quality=90)
        p.stdin.write(img.tobytes())
        if i % 60 == 0:
            print("frame %d/%d" % (i, NFR), flush=True)
    p.stdin.close()
    p.wait()
    print("done", mp4, os.path.getsize(mp4))

if __name__ == "__main__":
    main()
