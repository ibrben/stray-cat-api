"""Run with RAQM-enabled Python: python3 tests/test_social_image_renderer.py /path/to/render.py."""
import base64
import io
import json
import subprocess
import sys
from PIL import Image, ImageDraw

renderer = sys.argv[1]
cover = Image.new('RGB', (1800, 800), '#38765b')
ImageDraw.Draw(cover).rectangle((900, 0, 1800, 800), fill='#9a713c')
buffer = io.BytesIO(); cover.save(buffer, 'JPEG')
def render(**changes):
    data = dict(title='ลมหายใจที่ปาย : เมื่อเรารู้จักกัน', publisher='ผู้เขียน HomeStray', date='Dec 03, 2026', cover=None)
    data.update(changes)
    return subprocess.run([sys.executable, renderer], input=json.dumps(data).encode(), capture_output=True, timeout=10)
for data in [dict(), dict(cover=base64.b64encode(buffer.getvalue()).decode()), dict(title='ภาษาไทยที่ยาวมากและมีสระวรรณยุกต์ ' * 5), dict(title='An English title with mixed ภาษาไทย and generous margins')]:
    result = render(**data)
    assert result.returncode == 0, result.stderr.decode()
    image = Image.open(io.BytesIO(result.stdout))
    assert image.size == (1200, 630) and image.format == 'PNG'
    if data.get('cover'):
        image.save('/tmp/straycat-og-cover.png')
assert render(cover=base64.b64encode(b'not an image').decode()).returncode != 0
print('PASS: missing cover, cover crop, long Thai, mixed English/Thai, invalid cover')
