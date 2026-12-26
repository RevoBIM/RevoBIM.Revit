# -*- coding: utf-8 -*-
"""Draws icon.png: a legend, and the arrow that scales it.
Run by hand with plain Python and Pillow; Revit never loads it."""
import os
from PIL import Image, ImageDraw

BLUE, ORANGE = (79, 163, 227, 255), (232, 145, 45, 255)
S = 8


def draw(size=96):
    im = Image.new('RGBA', (96 * S, 96 * S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)

    def box(x0, y0, x1, y1):
        return [x0 * S, y0 * S, x1 * S, y1 * S]

    # the legend: a sheet with three rows, a symbol and its words on each
    d.rounded_rectangle(box(5, 5, 73, 80), 8 * S, outline=BLUE, width=6 * S)
    d.rectangle(box(17, 18, 29, 30), fill=BLUE)
    d.ellipse(box(16, 36, 30, 50), fill=BLUE)
    d.polygon([(23 * S, 55 * S), (31 * S, 68 * S), (15 * S, 68 * S)],
              fill=BLUE)
    d.rounded_rectangle(box(37, 21, 61, 27), 3 * S, fill=BLUE)
    d.rounded_rectangle(box(37, 40, 55, 46), 3 * S, fill=BLUE)

    # clear ground for the arrow, then the arrow
    d.polygon([(38 * S, 52 * S), (62 * S, 40 * S), (96 * S, 70 * S),
               (96 * S, 96 * S), (62 * S, 96 * S)], fill=(0, 0, 0, 0))
    d.line([(56 * S, 56 * S), (83 * S, 83 * S)], fill=ORANGE, width=8 * S)
    d.polygon([(46 * S, 46 * S), (69 * S, 50 * S), (50 * S, 69 * S)],
              fill=ORANGE)
    d.polygon([(93 * S, 93 * S), (70 * S, 89 * S), (89 * S, 70 * S)],
              fill=ORANGE)
    return im.resize((size, size), Image.LANCZOS)


if __name__ == '__main__':
    here = os.path.dirname(os.path.abspath(__file__))
    draw().save(os.path.join(here, 'icon.png'))
