"""Create the original geometric application icon; Python is a developer-only tool."""
import struct
from pathlib import Path

size = 64
pixels = bytearray()
for y in reversed(range(size)):
    for x in range(size):
        color = (25, 30, 39, 255)
        if 19 <= x <= 44 and 8 <= y <= 55:
            color = (117, 213, 207, 255)
        if 22 <= x <= 41 and 12 <= y <= 51:
            color = (25, 30, 39, 255)
        if 27 <= x <= 36 and 14 <= y <= 16:
            color = (117, 213, 207, 255)
        if (30 <= x <= 33 and 25 <= y <= 41) or (abs(x - 31.5) <= y - 34 and 35 <= y <= 41):
            color = (117, 213, 207, 255)
        r, g, b, a = color
        pixels.extend((b, g, r, a))
mask = bytes(((size + 31) // 32) * 4 * size)
dib = struct.pack('<IiiHHIIiiII', 40, size, size * 2, 1, 32, 0, len(pixels), 0, 0, 0, 0) + pixels + mask
header = struct.pack('<HHH', 0, 1, 1) + struct.pack('<BBBBHHII', size, size, 0, 0, 1, 32, len(dib), 22)
Path(__file__).resolve().parents[1].joinpath('src/App.UI/app.ico').write_bytes(header + dib)
