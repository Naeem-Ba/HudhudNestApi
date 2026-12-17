#!/usr/bin/env python3
"""Builds the review sheet from the derivatives that review-real-photos.mjs wrote: for each photo the OLD logo and the NEW logo
side by side, plus the bottom-right corner of each at 3x so the logo edge can be judged on bright and dark areas.
Reads only the output folder. Writes review-sheet-NN.png next to the derivatives. Nothing is uploaded."""
import argparse, glob, os, sys
from PIL import Image, ImageDraw

ap = argparse.ArgumentParser()
ap.add_argument('out'); ap.add_argument('--old', default='v1'); ap.add_argument('--new', default='v3')
a = ap.parse_args()
olds = sorted(glob.glob(os.path.join(a.out, f'*-old-{a.old}.jpg')))
if not olds: sys.exit('no derivatives found')
W = 900
for o in olds:
    n = os.path.basename(o).split('-')[0]
    nw = os.path.join(a.out, f'{n}-new-{a.new}.jpg')
    if not os.path.exists(nw): continue
    imgs = [Image.open(o).convert('RGB'), Image.open(nw).convert('RGB')]
    names = [f'OLD  (test cloud wm_{a.old})', f'NEW  (test cloud wm_{a.new}, adopted design)']
    full = [i.resize((W, round(i.height * W / i.width))) for i in imgs]
    corner = []
    for i in imgs:
        cw, ch = round(i.width * 0.30), round(i.height * 0.22)
        c = i.crop((i.width - cw, i.height - ch, i.width, i.height))
        corner.append(c.resize((W, round(c.height * W / c.width))))
    h = max(f.height for f in full) + max(c.height for c in corner) + 80
    sheet = Image.new('RGB', (W * 2 + 30, h), (24, 24, 24)); d = ImageDraw.Draw(sheet)
    for k in range(2):
        x = 10 + k * (W + 10)
        d.text((x, 6), names[k], fill=(235, 235, 235))
        sheet.paste(full[k], (x, 26))
        y2 = 26 + max(f.height for f in full) + 20
        d.text((x, y2 - 16), 'bottom-right corner, 3x', fill=(180, 180, 180))
        sheet.paste(corner[k], (x, y2))
    p = os.path.join(a.out, f'review-sheet-{n}.png'); sheet.save(p); print(p)
