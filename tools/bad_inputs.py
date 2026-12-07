"""Feeds malformed and edge-case inputs through the real parser.

A tool that crashes with a stack trace on a truncated file is not usable by anyone who is
not a developer. This checks that each bad input produces a sentence rather than an
unhandled exception, and that a valid-but-empty file is distinguishable from a broken one.
"""
import os
import shutil
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
OUT = os.path.join(REPO, "tools", "bad-inputs")
shutil.rmtree(OUT, ignore_errors=True)
os.makedirs(OUT, exist_ok=True)

GOOD = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")
raw = open(GOOD, "rb").read()

cases = {}

# 1. Empty file.
cases["empty.sup"] = b""

# 2. Not a SUP at all, just text.
cases["text.sup"] = "这不是字幕文件\n".encode("utf-8") * 50

# 3. Truncated mid-segment: the header promises a payload that is not there.
cases["truncated.sup"] = raw[: len(raw) // 3]

# 4. Header-only: a valid first header, then nothing.
cases["header-only.sup"] = raw[:13]

# 5. A single segment with a bogus type byte.
bogus = bytearray(raw[:13])
bogus[10] = 0x7F
cases["bogus-type.sup"] = bytes(bogus)

# 6. Valid header, absurd declared size.
absurd = bytearray(raw[:13])
absurd[11] = 0xFF
absurd[12] = 0xFF
cases["absurd-size.sup"] = bytes(absurd)

# 7. Two concatenated valid files, which a careless reader could mis-frame.
cases["doubled.sup"] = raw + raw

for name, data in cases.items():
    with open(os.path.join(OUT, name), "wb") as f:
        f.write(data)

results = []
for name in cases:
    path = os.path.join(OUT, name)
    proc = subprocess.run(
        ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Cli"), "--no-build", "--", path],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", timeout=300)

    combined = (proc.stdout or "") + (proc.stderr or "")
    crashed = "Unhandled exception" in combined or "System." in combined and proc.returncode not in (0, 2)
    events = ""

    for line in combined.splitlines():
        if line.startswith("events(raw)"):
            events = line.split(":", 1)[1].strip()

    results.append((name, proc.returncode, events, crashed, combined.strip().splitlines()[:2]))

print("%-20s %-4s %-8s %-8s %s" % ("case", "rc", "events", "crashed", "first output"))
for name, rc, events, crashed, head in results:
    print("%-20s %-4d %-8s %-8s %s" % (name, rc, events, "YES" if crashed else "no", head[0] if head else ""))
    if crashed:
        for line in head:
            print("     ", line)

sys.exit(1 if any(r[3] for r in results) else 0)
