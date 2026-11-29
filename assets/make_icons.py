"""Generates original NativeWrite icons (run: python3 make_icons.py)."""
from PIL import Image, ImageDraw
import math

S = 1024  # supersampled canvas
BLUE = (47, 98, 240, 255)
DEEP = (28, 64, 190, 255)
WHITE = (255, 255, 255, 255)

def base():
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([40, 40, S - 40, S - 40], radius=230, fill=BLUE)
    return im, d

def ink_wave(d, y, amp, width, x0=210, x1=600):
    pts = []
    n = 600
    for i in range(n):
        t = i / (n - 1)
        x = x0 + (x1 - x0) * t
        pts.append((x, y - amp * math.sin(t * math.pi * 1.6)))
    for (px, py) in pts:  # stamped round brush, like real ink
        r = width / 2
        d.ellipse([px - r, py - r, px + r, py + r], fill=WHITE)
    return pts[-1]

def nib(d, tip, angle_deg, length=330, half=78):
    a = math.radians(angle_deg)
    ux, uy = math.cos(a), math.sin(a)          # from tip toward the pen body
    px, py = -uy, ux
    tx, ty = tip
    shoulder = (tx + ux * length * 0.55, ty + uy * length * 0.55)
    end = (tx + ux * length, ty + uy * length)
    body = [tip,
            (shoulder[0] + px * half, shoulder[1] + py * half),
            (end[0] + px * half * 0.9, end[1] + py * half * 0.9),
            (end[0] - px * half * 0.9, end[1] - py * half * 0.9),
            (shoulder[0] - px * half, shoulder[1] - py * half)]
    d.polygon(body, fill=WHITE)
    # slit and breather hole
    hole = (tx + ux * length * 0.42, ty + uy * length * 0.42)
    d.line([tip, hole], fill=BLUE, width=18)
    d.ellipse([hole[0] - 26, hole[1] - 26, hole[0] + 26, hole[1] + 26], fill=BLUE)
    # cap band
    c1 = (tx + ux * length * 0.78, ty + uy * length * 0.78)
    d.line([(c1[0] + px * half * 0.95, c1[1] + py * half * 0.95), (c1[0] - px * half * 0.95, c1[1] - py * half * 0.95)], fill=BLUE, width=22)

def app_icon():
    im, d = base()
    end = ink_wave(d, 640, 90, 58)
    nib(d, (end[0] + 30, end[1] - 30), -45)
    return im

def capture_icon():
    im, d = base()
    w, L, m = 64, 190, 210
    for (x, y, sx, sy) in [(m, m, 1, 1), (S - m, m, -1, 1), (m, S - m, 1, -1), (S - m, S - m, -1, -1)]:
        d.line([(x, y + sy * L), (x, y), (x + sx * L, y)], fill=WHITE, width=w, joint="curve")
        d.ellipse([x - w / 2, y - w / 2, x + w / 2, y + w / 2], fill=WHITE)
    end = ink_wave(d, 600, 60, 46, x0=330, x1=600)
    nib(d, (end[0] + 24, end[1] - 24), -45, length=240, half=56)
    return im

def save(im, name):
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    imgs = [im.resize((s, s), Image.LANCZOS) for s in sizes]
    imgs[-1].save(f"{name}.ico", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
    im.resize((512, 512), Image.LANCZOS).save(f"{name}.png")
    im.resize((150, 150), Image.LANCZOS).save(f"{name}-150.png")

save(app_icon(), "NativeWrite")
save(capture_icon(), "NativeWriteCapture")
print("icons written")
