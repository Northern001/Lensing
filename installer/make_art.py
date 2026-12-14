"""Generate the Inno Setup wizard images (2x, downscaled by Setup).

Run from the repo root: py installer/make_art.py
Outputs: installer/art/wizard.bmp (328x628), installer/art/wizard-small.bmp (110x110)
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[1]
ART = ROOT / "installer" / "art"
ART.mkdir(parents=True, exist_ok=True)
ICON = Image.open(ROOT / "src" / "app.ico").convert("RGBA")
ICON = ICON.resize((190, 190), Image.LANCZOS)

W, H = 328, 628
FONT_SEMI = r"C:\Windows\Fonts\seguisb.ttf"
FONT_CN = r"C:\Windows\Fonts\msyh.ttc"
FONT_UI = r"C:\Windows\Fonts\segoeui.ttf"


def lerp(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


# Warm ivory background.
bg = Image.new("RGB", (W, H))
px = bg.load()
top, bottom = (251, 248, 241), (242, 232, 212)
for y in range(H):
    c = lerp(top, bottom, y / (H - 1))
    for x in range(W):
        px[x, y] = c
d = ImageDraw.Draw(bg, "RGBA")

# Soft glow behind the mark.
for r, alpha in ((150, 16), (120, 22), (92, 30)):
    d.ellipse((W // 2 - r, 190 - r, W // 2 + r, 190 + r),
              fill=(214, 178, 96, alpha))

# Concentric lens rings.
for r, alpha in ((132, 34), (148, 26), (164, 18)):
    d.arc((W // 2 - r, 190 - r, W // 2 + r, 190 + r), 200, 340,
          fill=(196, 158, 78, alpha), width=2)

# App mark with a soft drop shadow.
shadow = Image.new("RGBA", bg.size, (0, 0, 0, 0))
sd = ImageDraw.Draw(shadow)
sd.ellipse((W // 2 - 92, 190 + 60, W // 2 + 92, 190 + 92), fill=(120, 96, 50, 26))
shadow = shadow.filter(ImageFilter.GaussianBlur(10))
bg.paste(shadow, (0, 0), shadow)
bg.paste(ICON, (W // 2 - ICON.width // 2, 190 - ICON.height // 2), ICON)

# Wordmark + tagline.
d = ImageDraw.Draw(bg, "RGBA")
title_font = ImageFont.truetype(FONT_SEMI, 46)
tag_font = ImageFont.truetype(FONT_CN, 18)
small_font = ImageFont.truetype(FONT_UI, 14)

title = "Lensing"
tw = d.textlength(title, font=title_font)
d.text(((W - tw) / 2, 330), title, font=title_font, fill=(38, 38, 38))

d.line((W // 2 - 26, 398, W // 2 + 26, 398), fill=(198, 160, 82), width=2)

tag = "下载，聚焦每一束光"
tw = d.textlength(tag, font=tag_font)
d.text(((W - tw) / 2, 414), tag, font=tag_font, fill=(138, 120, 82))

foot = "Windows 10 / 11 · x64"
tw = d.textlength(foot, font=small_font)
d.text(((W - tw) / 2, H - 52), foot, font=small_font, fill=(160, 150, 130))

bg.save(ART / "wizard.bmp", "BMP")

# Small header image: icon on a soft ivory badge.
small = Image.new("RGB", (110, 110), (255, 255, 255))
sd = ImageDraw.Draw(small, "RGBA")
sd.ellipse((9, 9, 101, 101), fill=(247, 242, 232, 255),
           outline=(226, 209, 176, 160), width=1)
ic = Image.open(ROOT / "src" / "app.ico").convert("RGBA").resize((76, 76), Image.LANCZOS)
small.paste(ic, (17, 17), ic)
small.save(ART / "wizard-small.bmp", "BMP")
print("wrote", ART / "wizard.bmp", ART / "wizard-small.bmp")
