"""Strict SRT validation of the product's actual output artifact.

Unit tests cover SrtWriter's formatting; this checks a real file end to end: cue numbering,
timestamp monotonicity, no empty cues, no cue that ends before it starts, and a sane
duration distribution. It is the artifact the user opens in a player, so it deserves a check
that does not share code with the writer.
"""
import re
import sys

CUE_TIME = re.compile(r"^(\d{2}):(\d{2}):(\d{2}),(\d{3}) --> (\d{2}):(\d{2}):(\d{2}),(\d{3})$")


def to_ms(h, m, s, ms):
    return ((int(h) * 60 + int(m)) * 60 + int(s)) * 1000 + int(ms)


def validate(path):
    raw = open(path, encoding="utf-8").read()
    if raw.startswith("\ufeff"):
        return ["file starts with a BOM"]

    blocks = [b for b in re.split(r"\r?\n\r?\n", raw.strip()) if b.strip()]
    problems = []

    expected = 1
    previous_start = -1
    previous_end = -1
    durations = []

    for block in blocks:
        lines = block.split("\n")
        if len(lines) < 3:
            problems.append("cue %d has %d lines" % (expected, len(lines)))
            continue

        number = lines[0].strip()
        if number != str(expected):
            problems.append("cue number %r where %d was expected" % (number, expected))
            continue

        match = CUE_TIME.match(lines[1].strip())
        if not match:
            problems.append("cue %d has a malformed time line: %r" % (expected, lines[1]))
            continue

        start = to_ms(*match.groups()[0:4])
        end = to_ms(*match.groups()[4:8])

        if end <= start:
            problems.append("cue %d ends at or before it starts (%d -> %d)" % (expected, start, end))
        if start < previous_start:
            problems.append("cue %d starts before cue %d" % (expected, expected - 1))
        if previous_end >= 0 and start < previous_end:
            problems.append("cue %d overlaps cue %d by %d ms" % (expected, expected - 1, previous_end - start))

        text = "\n".join(lines[2:])
        if not text.strip():
            problems.append("cue %d has no text" % expected)
        if "\\n" in text:
            problems.append("cue %d contains a literal backslash-n instead of a line break" % expected)

        durations.append(end - start)
        previous_start = start
        previous_end = end
        expected += 1

    stats = {
        "cues": len(blocks),
        "min_ms": min(durations) if durations else 0,
        "max_ms": max(durations) if durations else 0,
        "under_100ms": sum(1 for d in durations if d < 100),
        "over_10s": sum(1 for d in durations if d > 10_000),
    }
    return problems, stats


ok = True
for path in sys.argv[1:]:
    problems, stats = validate(path)
    print("%s: %s" % (path, stats))
    if problems:
        ok = False
        for p in problems[:10]:
            print("   PROBLEM:", p)
    else:
        print("   clean")

sys.exit(0 if ok else 1)
