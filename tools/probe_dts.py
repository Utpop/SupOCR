"""Do the timestamps ever go backwards, and does DTS say anything PTS does not?

The reader parses DTS and never uses it. If DTS disagrees with PTS the stream is damaged, and
the parser is the layer that should say so: nothing downstream can tell a real 40 ms cue from a
timestamp that wrapped or a segment that is out of order.
"""
import struct
import sys

def scan(path):
    data = open(path, "rb").read()
    i = 0
    backwards = 0
    dts_diff = 0
    count = 0
    prev = None

    while i + 13 <= len(data):
        if data[i:i+2] != b"PG":
            break
        pts, dts = struct.unpack(">II", data[i+2:i+10])
        kind = data[i+10]
        size = struct.unpack(">H", data[i+11:i+13])[0]
        count += 1

        if pts != dts:
            dts_diff += 1
        if prev is not None and pts < prev:
            backwards += 1
        prev = pts
        i += 13 + size

    return count, backwards, dts_diff, i

for path in sys.argv[1:]:
    count, backwards, dts_diff, end = scan(path)
    print(f"{path.split(chr(92))[-1][:34]:36} segments={count:6} pts_backwards={backwards:4} dts!=pts={dts_diff:6} bytes={end}")
