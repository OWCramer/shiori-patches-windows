# Draws the app icon (a white bookmark on a lacquer-red rounded square) as PNGs and an .ico.
# Pure Python, so it runs anywhere: python3 tools/make_icon.py src/ShioriPatches.App/Assets
import struct, sys, zlib
from pathlib import Path

RED = (176, 48, 48)
WHITE = (255, 255, 255)

def inside_rounded(x, y, r):
    cx = min(max(x, r), 1 - r); cy = min(max(y, r), 1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r

def inside_bookmark(x, y):
    # A ribbon from y 0.18 to 0.82, x 0.34..0.66, with a V notch at the bottom.
    if not (0.34 <= x <= 0.66 and 0.18 <= y <= 0.82): return False
    notch = 0.82 - 0.16 * (1 - abs(x - 0.5) / 0.16)
    return y <= notch

def render(size, ss=4):
    rows = []
    for py in range(size):
        row = bytearray([0])
        for px in range(size):
            acc = [0, 0, 0, 0]
            for sy in range(ss):
                for sx in range(ss):
                    x = (px + (sx + .5) / ss) / size; y = (py + (sy + .5) / ss) / size
                    if not inside_rounded(x, y, 0.22): continue
                    c = WHITE if inside_bookmark(x, y) else RED
                    acc[0] += c[0]; acc[1] += c[1]; acc[2] += c[2]; acc[3] += 255
            n = ss * ss; a = acc[3] // n
            row += bytes([acc[0] // max(1, acc[3] // 255), acc[1] // max(1, acc[3] // 255), acc[2] // max(1, acc[3] // 255), a]) if a else bytes(4)
        rows.append(bytes(row))
    raw = b"".join(rows)
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")

out = Path(sys.argv[1]); out.mkdir(parents=True, exist_ok=True)
sizes = [16, 24, 32, 48, 64, 256]
pngs = {s: render(s) for s in sizes}
(out / "AppIcon.png").write_bytes(pngs[64])
header = struct.pack("<HHH", 0, 1, len(sizes)); offset = 6 + 16 * len(sizes); entries = b""; data = b""
for s in sizes:
    p = pngs[s]
    entries += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), offset + len(data)); data += p
(out / "AppIcon.ico").write_bytes(header + entries + data)
print("wrote", out)
