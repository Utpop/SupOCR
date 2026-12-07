"""Checks the exported SRT against what a player actually requires.

The writer's own Validate() is a lint, not a gate, and it runs on the in-memory lines rather
than on the file. This reads the produced file and applies the SubRip rules a player relies
on: strictly increasing cues, no zero-length cue, no cue whose text is only a line break.
"""
import re
import sys

CUE = re.compile(r"^(\d{2}):(\d{2}):(\d{2}),(\d{3}) --> (\d{2}):(\d{2}):(\d{2}),(\d{3})$")


def ms(g):
    return ((int(g[0]) * 60 + int(g[1])) * 60 + int(g[2])) * 1000 + int(g[3])


problems = []
path = sys.argv[1]
raw = open(path, encoding="utf-8").read()

if raw.startswith("\ufeff"):
    problems.append("BOM present")

blocks = [b for b in re.split(r"\r?\n\r?\n", raw.strip()) if b.strip()]
prev_end = -1
prev_start = -1

for index, block in enumerate(blocks, start=1):
    lines = block.split("\n")
    if lines[0].strip() != str(index):
        problems.append("cue %d numbered %r" % (index, lines[0]))
        continue

    m = CUE.match(lines[1].strip())
    if not m:
        problems.append("cue %d malformed time line %r" % (index, lines[1]))
        continue

    g = m.groups()
    start, end = ms(g[0:4]), ms(g[4:8])

    if end <= start:
        problems.append("cue %d zero or negative length" % index)
    if start < prev_start:
        problems.append("cue %d starts before cue %d" % (index, index - 1))
    if start < prev_end:
        problems.append("cue %d overlaps cue %d by %d ms" % (index, index - 1, prev_end - start))

    text = "\n".join(lines[2:])
    if not text.strip():
        problems.append("cue %d has blank text" % index)
    if text.strip() == "\\n":
        problems.append("cue %d text is only a line break" % index)
    if "\\n" in text:
        problems.append("cue %d contains a literal backslash-n" % index)

    prev_start, prev_end = start, end

print("cues:", len(blocks), "problems:", len(problems))
for p in problems[:12]:
    print("  ", p)
sys.exit(1 if problems else 0)
