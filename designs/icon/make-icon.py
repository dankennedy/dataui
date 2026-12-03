"""Draws the DataUi app icon and writes the PNG and Windows .ico used by the app.

A white database cylinder on a blue rounded square, with table rows and columns on the
cylinder. Sizes of 24 px and below drop the column lines and use thicker strokes so they stay
crisp. Run from the repository root: python designs/icon/make-icon.py (needs Pillow).
"""
from pathlib import Path

from PIL import Image, ImageDraw

CANVAS = 1024
SUPERSAMPLE = 4
OUT = Path('src/DataUi.App/Assets/Icon')

TOP_BLUE = (37, 99, 235)
BOTTOM_BLUE = (30, 58, 138)
WHITE = (255, 255, 255)
LID = (219, 234, 254)
LINE = (37, 99, 235)


def draw(detailed: bool) -> Image.Image:
    size = CANVAS * SUPERSAMPLE
    s = SUPERSAMPLE

    def px(value: float) -> int:
        return round(value * s)

    gradient = Image.new('RGB', (1, size))
    for y in range(size):
        t = y / (size - 1)
        gradient.putpixel((0, y), tuple(round(a + (b - a) * t) for a, b in zip(TOP_BLUE, BOTTOM_BLUE)))
    gradient = gradient.resize((size, size))

    inset, radius = (40, 200) if detailed else (24, 180)
    mask = Image.new('L', (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle((px(inset), px(inset), px(CANVAS - inset), px(CANVAS - inset)), px(radius), fill=255)
    image = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    image.paste(gradient, (0, 0), mask)

    d = ImageDraw.Draw(image)
    left, right = (232, 792) if detailed else (212, 812)
    top, bottom, ry = (290, 770, 96) if detailed else (280, 780, 110)
    stroke = 24 if detailed else 56

    # Body: a rectangle between the two ellipse centres plus the bottom ellipse.
    body = Image.new('L', (size, size), 0)
    b = ImageDraw.Draw(body)
    b.rectangle((px(left), px(top), px(right), px(bottom)), fill=255)
    b.ellipse((px(left), px(bottom - ry), px(right), px(bottom + ry)), fill=255)
    image.paste(WHITE, (0, 0), body)

    # Rows and columns are drawn on their own layer and clipped to the body, so line ends stop
    # exactly at its outline.
    lines = Image.new('L', (size, size), 0)
    ld = ImageDraw.Draw(lines)
    rows = [top + (bottom - top) * f for f in ((1 / 3, 2 / 3) if detailed else (0.5,))]
    for y in rows:
        ld.arc((px(left), px(y - ry), px(right), px(y + ry)), 0, 180, fill=255, width=px(stroke))

    if detailed:
        for x in (left + (right - left) / 3, left + 2 * (right - left) / 3):
            ld.line((px(x), px(top), px(x), px(bottom + ry)), fill=255, width=px(stroke))

    image.paste(LINE, (0, 0), Image.composite(lines, Image.new('L', (size, size), 0), body))

    # Lid on top, drawn last so it covers the tops of the column lines.
    d.ellipse((px(left), px(top - ry), px(right), px(top + ry)), fill=LID, outline=WHITE, width=px(stroke))
    return image.resize((CANVAS, CANVAS), Image.LANCZOS)


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    detailed = draw(detailed=True)
    simple = draw(detailed=False)
    detailed.save(OUT / 'dataui.png')
    frames = [(simple if size <= 24 else detailed).resize((size, size), Image.LANCZOS) for size in (16, 20, 24, 32, 48, 64, 128, 256)]
    frames[-1].save(OUT / 'dataui.ico', format='ICO', append_images=frames[:-1],
                    sizes=[frame.size for frame in frames])
    preview = Image.new('RGBA', (16 + 24 + 32 + 48 + 64 + 256 + 70, 256), (243, 243, 243, 255))
    x = 0
    for frame in frames:
        if frame.width in (20, 128):
            continue
        preview.paste(frame, (x, 256 - frame.height), frame)
        x += frame.width + 10
    preview.save(Path('designs/icon/preview.png'))


if __name__ == '__main__':
    main()
