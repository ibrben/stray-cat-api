"""Pillow + RAQM (HarfBuzz/FriBidi) Thai/English social-card renderer. JSON stdin, PNG stdout."""
import base64
import io
import json
import sys
import unicodedata
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageOps, features

if not features.check('raqm'):
    raise RuntimeError('Pillow must include RAQM for Thai shaping')
Image.MAX_IMAGE_PIXELS = 24_000_000
payload = json.load(sys.stdin)
font_path = str(Path(__file__).parent / 'assets' / 'NotoSansThai.ttf')
def font(size):
    return ImageFont.truetype(font_path, size, layout_engine=ImageFont.Layout.RAQM)

def clusters(text):
    out = []
    for char in text:
        if out and (unicodedata.category(char).startswith('M') or char == '\u0e33'):
            out[-1] += char
        else:
            out.append(char)
    return out

def wrap(text, face, width):
    lines, line = [], ''
    for part in clusters(' '.join(text.split())):
        if line and face.getlength(line + part) > width:
            # Prefer an English word boundary; Thai falls back to mark-safe clusters.
            split = line.rfind(' ')
            if split > len(line) // 2:
                lines.append(line[:split]); line = line[split+1:] + part
            else:
                lines.append(line.rstrip()); line = part.lstrip()
        else:
            line += part
    if line: lines.append(line)
    return lines

cover = payload.get('cover')
if cover:
    with Image.open(io.BytesIO(base64.b64decode(cover))) as source:
        if source.format not in ('JPEG', 'PNG', 'WEBP') or source.width * source.height > 24_000_000:
            raise ValueError('Unsupported or oversized cover')
        source.load()
        canvas = ImageOps.fit(ImageOps.exif_transpose(source).convert('RGB'), (1200, 630), centering=(.5, .5)).convert('RGBA')
else:
    canvas = Image.new('RGBA', (1200, 630), '#153c30')
    draw = ImageDraw.Draw(canvas)
    draw.ellipse((700, -260, 1450, 490), fill='#285642')
    draw.text((64, 64), 'HOMESTRAY', font=font(46), fill='#c1d6b9')
shade = Image.new('RGBA', canvas.size)
pixels = ImageDraw.Draw(shade)
for y in range(630):
    pixels.line((0, y, 1200, y), fill=(0, 0, 0, int(35 + 195 * (y / 629) ** 1.6)))
canvas = Image.alpha_composite(canvas, shade)
draw = ImageDraw.Draw(canvas)
for size in range(58, 27, -2):
    title_font = font(size)
    lines = wrap(payload['title'], title_font, 1072)
    if len(lines) * (size + 22) <= 300: break
if len(lines) * (size + 22) > 300:
    raise ValueError('Title cannot fit safely')
y = 500 - len(lines) * (size + 22)
for line in lines:
    draw.text((64, y), line, font=title_font, fill='white', stroke_width=1)
    y += size + 22
publisher = payload['publisher']
initial = clusters(publisher)[0].upper() if publisher else 'H'
draw.ellipse((64, 530, 124, 590), fill='#4b735a')
draw.text((94, 558), initial, font=font(30), anchor='mm', fill='white')
name = publisher
while font(28).getlength(name) > 650:
    name = ''.join(clusters(name)[:-2]) + '…'
draw.text((144, 543), name, font=font(28), fill='#dedede')
draw.text((1136, 543), payload['date'], font=font(28), anchor='ra', fill='#dedede')
canvas.convert('RGB').save(sys.stdout.buffer, format='PNG')
