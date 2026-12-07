"""Whether the palette id matters.

A display set names the palette it uses. If the decoder keeps whichever PDS arrived last and
ignores the id, a stream that defines two palettes and switches between them by id will show
the wrong colours — or, for text, the wrong alpha — without any error.
"""
import os
import struct
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-palid")


def seg(pts, kind, payload):
    return b"PG" + struct.pack(">II", pts, pts) + bytes([kind]) + struct.pack(">H", len(payload)) + payload


def pcs(objects, palette_id, comp=1):
    body = struct.pack(">HH", 1920, 1080) + bytes([0x10]) + struct.pack(">H", comp)
    body += bytes([0x00, 0x00, palette_id, objects])
    for _ in range(objects):
        body += struct.pack(">HBH", 0, 0, 0) + b"\x00" + struct.pack(">HH", 0, 0)
    return seg(0, 0x16, body)


def wds(x, y, w, h):
    return seg(0, 0x17, bytes([1, 0]) + struct.pack(">HHHH", x, y, w, h))


def pds(pid, entry_y):
    return seg(0, 0x14, bytes([pid, 0, 1, entry_y, 128, 128, 255]))


def ods(w, h, data):
    body = struct.pack(">H", 0) + bytes([0, 0xC0]) + w.to_bytes(3, "big") + struct.pack(">HH", w, h) + data
    return seg(0, 0x15, body)


END = seg(0, 0x80, b"")

# Palette 0 = white, palette 1 = black. The composition names palette 1.
stream = b""
stream += pds(0, 235) + pds(1, 16)
stream += pcs(1, palette_id=1) + wds(100, 100, 8, 1) + ods(8, 1, b"\x01" * 8 + b"\x00\x00") + END
stream += seg(0, 0x16, struct.pack(">HH", 1920, 1080) + bytes([0x10]) + struct.pack(">H", 2) + bytes([0x00, 0x00, 0, 0])) + END

path = os.path.join(DATA, "palid.sup")
os.makedirs(DATA, exist_ok=True)
open(path, "wb").write(stream)

out = subprocess.run(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Cli"), "--no-build",
     "--", path, "--region-images", os.path.join(DATA, "regions")],
    cwd=REPO, capture_output=True, text=True, encoding="utf-8")
print(out.stdout[-700:])

# Read the produced region PNG's first ink pixel to see which colour was used.
import glob
files = sorted(glob.glob(os.path.join(DATA, "regions", "*.png")))
print("regions:", len(files))
if files:
    import zlib
    raw = open(files[0], "rb").read()
    print("png bytes:", len(raw))
