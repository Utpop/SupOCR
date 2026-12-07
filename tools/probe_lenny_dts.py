"""What the backwards timestamps in 伦尼 look like.

7420 of 14900 segments carry a PTS lower than the one before. The CLI reports zero warnings, so
the parser either handles it deliberately or is silently mis-ordering the timeline.
"""
import struct

path = r"C:\Users\LocalAcc\Documents\SUPTOSRT\SUPaa\伦尼的故事 Lenny (1974).sup"
data = open(path, "rb").read()

i = 0
prev = None
shown = 0
drops = []

while i + 13 <= len(data) and data[i:i+2] == b"PG":
    pts, dts = struct.unpack(">II", data[i+2:i+10])
    kind = data[i+10]
    size = struct.unpack(">H", data[i+11:i+13])[0]

    if prev is not None and pts < prev:
        drops.append((i, prev, pts, kind))
    prev = pts
    i += 13 + size

print("total drops:", len(drops))
for off, before, after, kind in drops[:6]:
    print(f"  offset={off:9} kind=0x{kind:02x} {before} -> {after} (delta {after - before})")

print("last drops:")
for off, before, after, kind in drops[-3:]:
    print(f"  offset={off:9} kind=0x{kind:02x} {before} -> {after} (delta {after - before})")

# Is it one big wrap or many small local inversions?
big = [d for d in drops if abs(d[2] - d[1]) > 90_000 * 60]
print("drops larger than a minute:", len(big))
