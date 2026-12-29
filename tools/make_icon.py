#!/usr/bin/env python3
"""Generate sniprelay.ico (multi-size) by drawing a camera + crop-corner icon.
Run: python3 tools/make_icon.py   (needs Pillow)"""
from PIL import Image, ImageDraw
import os

S = 1024  # supersample, downscale for each ico size
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# rounded-square background, dark teal
d.rounded_rectangle([40, 40, S - 40, S - 40], radius=210, fill=(13, 84, 84, 255))
d.rounded_rectangle([40, 40, S - 40, S - 40], radius=210, outline=(45, 212, 191, 255), width=26)

# camera body
d.rounded_rectangle([190, 330, 834, 730], radius=70, fill=(245, 250, 250, 255))
# camera top bump + shutter button
d.rounded_rectangle([400, 258, 624, 360], radius=36, fill=(245, 250, 250, 255))
d.ellipse([716, 272, 788, 344], fill=(45, 212, 191, 255))
# lens
d.ellipse([362, 392, 662, 692], fill=(13, 84, 84, 255))
d.ellipse([422, 452, 602, 632], fill=(45, 212, 191, 255))
d.ellipse([472, 502, 552, 582], fill=(8, 47, 47, 255))
d.ellipse([500, 478, 548, 526], fill=(255, 255, 255, 220))
# flash dot
d.ellipse([248, 392, 306, 450], fill=(251, 191, 36, 255))

# crop-corner accents (screenshot selection) in amber
w, L, m = 34, 150, 96
for (x, y, dx, dy) in [(m, m, 1, 1), (S - m, m, -1, 1), (m, S - m, 1, -1), (S - m, S - m, -1, -1)]:
    d.line([x, y, x + dx * L, y], fill=(251, 191, 36, 255), width=w)
    d.line([x, y, x, y + dy * L], fill=(251, 191, 36, 255), width=w)

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "sniprelay.ico")
sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
img.save(out, format="ICO", sizes=sizes)
img.resize((256, 256), Image.LANCZOS).save(
    os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "sniprelay.png"))
print("wrote", out, os.path.getsize(out), "bytes")
