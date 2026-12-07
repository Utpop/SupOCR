"""What a palette-update-only composition does today.

In PGS a composition can be marked palette-update-only: it redefines colours for objects that
are already on screen and is not a new subtitle. Real Blu-ray fades use it. The decoder parses
the flag and never reads it, so this measures the consequence.
"""
import json
import os
import struct
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-palupd")
os.makedirs(DATA, exist_ok=True)


def seg(pts, kind, payload):
    return b"PG" + struct.pack(">II", pts, pts) + bytes([kind]) + struct.pack(">H", len(payload)) + payload


def pcs(pts, obj_count, palette_update_only, state=0x00, comp=1):
    body = struct.pack(">HH", 1920, 1080) + bytes([0x10]) + struct.pack(">H", comp)
    body += bytes([state, 0x80 if palette_update_only else 0x00, 0x00, obj_count])
    # one object entry: id 0, window 0, no crop
    body += struct.pack(">HBH", 0, 0, 0) + struct.pack(">B", 0) + struct.pack(">HH", 0, 0)
    return seg(pts, 0x16, body)


def wds(pts, x, y, w, h):
    body = bytes([1, 0]) + struct.pack(">HHHH", x, y, w, h)
    return seg(pts, 0x17, body)


def pds(pts, y, alpha=255):
    return seg(pts, 0x14, bytes([0, 0, 1, y, 128, 128, alpha]))


def ods(pts, w, h, data):
    body = struct.pack(">H", 0) + bytes([0, 0xC0]) + w.to_bytes(3, "big")
    body += struct.pack(">HH", w, h) + data
    return seg(pts, 0x15, body)


def end(pts):
    return seg(pts, 0x80, b"")


TICKS = 90000

# Display set 1: one object, one row of 8 white pixels, palette entry 1 = white.
data = b"\x01" * 8 + b"\x00\x00"
stream = b""
stream += pcs(TICKS, 1, False) + wds(TICKS, 100, 100, 8, 1) + pds(TICKS, 235) + ods(TICKS, 8, 1, data) + end(TICKS)

# Display set 2: palette update only. Same composition, different palette, no ODS.
stream += pcs(2 * TICKS, 1, True) + pds(2 * TICKS, 16) + end(2 * TICKS)

# Display set 3: clear.
stream += pcs(3 * TICKS, 0, False) + end(3 * TICKS)

path = os.path.join(DATA, "palupd.sup")
open(path, "wb").write(stream)
print("wrote", path, len(stream), "bytes")

env = dict(os.environ)
env["SUPOCR_DATA"] = os.path.join(DATA, "store")
out = subprocess.run(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Cli"), "--no-build", "--", path, "--list"],
    cwd=REPO, capture_output=True, text=True, encoding="utf-8")

print(out.stdout[-1200:])
if out.stderr:
    print("stderr:", out.stderr[-400:])
