import struct

path = r"C:\Users\LocalAcc\Documents\SUPTOSRT\SUPaa\伦尼的故事 Lenny (1974).sup"
data = open(path, "rb").read()

i = 0
prev = None
shown = 0

while i + 13 <= len(data) and data[i:i+2] == b"PG":
    pts, dts = struct.unpack(">II", data[i+2:i+10])
    kind = data[i+10]
    size = struct.unpack(">H", data[i+11:i+13])[0]

    if prev is not None and shown < 10 and abs(pts - prev) > 1_000_000:
        print(f"offset={i:9} kind=0x{kind:02x} pts {prev} -> {pts}  delta={pts - prev}")
        shown += 1
    prev = pts
    i += 13 + size

# total span
print("final offset:", i, "of", len(data))
print("last pts:", prev)
