"""Drives an entire task through MCP: every page, every label, then export.

The point is scale. Reading three pages by hand proves a page is legible; it says nothing
about whether page 87 lands on the right cues, whether aliasing double-counts, whether the
export stays in PTS order across a hundred pages, or whether the store survives that many
read-modify-write cycles. This walks the whole film and checks the artifact.
"""
import json
import os
import re
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-scale")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

PROC = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

_id = [0]


def send(method, params=None):
    frame = {"jsonrpc": "2.0", "method": method}
    if params is not None:
        frame["params"] = params
    PROC.stdin.write(json.dumps(frame) + "\n")
    PROC.stdin.flush()


def call(method, params=None):
    _id[0] += 1
    frame = {"jsonrpc": "2.0", "id": _id[0], "method": method}
    if params is not None:
        frame["params"] = params
    PROC.stdin.write(json.dumps(frame) + "\n")
    PROC.stdin.flush()
    line = PROC.stdout.readline()
    if not line:
        raise SystemExit("server died: " + PROC.stderr.read()[-3000:])
    return json.loads(line)


def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        raise SystemExit("%s failed: %s" % (name, json.dumps(r["error"], ensure_ascii=False)))
    content = r["result"]["content"]
    return content


def text_of(content):
    return json.loads(content[0]["text"])


send("notifications/initialized")
call("initialize", {})

sample = os.path.join(REPO, "SUPaa", "海上花 (1998).sup")
created = text_of(tool("supocr_create_task",
                        {"path": sample, "taskId": "scale", "pageMode": "agent", "allowOverwrite": True}))
print("create:", json.dumps(created, ensure_ascii=False))
task_id = created["taskId"]
total_pages = created["pages"]

submitted = 0
accepted_total = 0
aliased = 0
seen_events = set()
mismatches = []

while True:
    content = tool("supocr_get_page", {"taskId": task_id})
    meta = text_of(content)
    if meta.get("done"):
        break

    page_number = meta["pageNumber"]
    labels = meta["labels"]

    # Echo the label back with a marker that carries the page number, so the exported SRT
    # proves which page each cue came from.
    rows = [{"label": label, "text": "%s@p%03d" % (label, page_number)} for label in labels]

    out = text_of(tool("supocr_submit_ocr", {
        "taskId": task_id,
        "pageNumber": page_number,
        "results": rows,
        "engineName": "scale-agent",
    }))

    accepted_total += out["accepted"]
    aliased += out["aliasFilled"]

    doc_page = json.loads(content[0]["text"])
    for label, event_id in doc_page["labels"].items():
        if event_id in seen_events:
            mismatches.append(("duplicate event across pages", page_number, event_id))
        seen_events.add(event_id)

    submitted += 1
    if submitted % 20 == 0:
        print("  pages done: %d/%d, accepted %d" % (submitted, total_pages, accepted_total))

print("pages submitted:", submitted, "labels accepted:", accepted_total, "alias filled:", aliased)
print("distinct events touched:", len(seen_events))

status = text_of(tool("supocr_get_status", {"taskId": task_id}))
print("status:", json.dumps({k: status[k] for k in
      ("events", "pages", "pendingPages", "submittedPages", "ocrResults", "missingText")}, ensure_ascii=False))
print("low coverage pages:", len(status.get("lowCoveragePages", [])))

srt_path = os.path.join(DATA, "scale.srt")
export = text_of(tool("supocr_export_srt", {
    "taskId": task_id, "outputPath": srt_path, "allowUnconfirmed": True}))
print("export:", json.dumps(export, ensure_ascii=False))

# The SRT is the artifact. Check it independently of the writer that produced it.
raw = open(srt_path, encoding="utf-8").read()
blocks = [b for b in re.split(r"\r?\n\r?\n", raw.strip()) if b.strip()]
CUE = re.compile(r"^(\d{2}):(\d{2}):(\d{2}),(\d{3}) --> (\d{2}):(\d{2}):(\d{2}),(\d{3})$")

previous_start = -1
problems = []
page_markers = 0

for index, block in enumerate(blocks, start=1):
    lines = block.split("\n")
    if lines[0].strip() != str(index):
        problems.append("cue %d numbered %r" % (index, lines[0]))
    m = CUE.match(lines[1].strip())
    if not m:
        problems.append("cue %d bad time line" % index)
        continue
    g = m.groups()
    start = ((int(g[0]) * 60 + int(g[1])) * 60 + int(g[2])) * 1000 + int(g[3])
    end = ((int(g[4]) * 60 + int(g[5])) * 60 + int(g[6])) * 1000 + int(g[7])
    if end <= start:
        problems.append("cue %d ends before it starts" % index)
    if start < previous_start:
        problems.append("cue %d out of order" % index)
    previous_start = start

    body = "\n".join(lines[2:])
    if "@p" in body:
        page_markers += 1

print("srt cues:", len(blocks), "with page marker:", page_markers, "problems:", len(problems))
for p in problems[:10]:
    print("   PROBLEM:", p)
for m in mismatches[:5]:
    print("   MISMATCH:", m)

PROC.stdin.close()
PROC.wait(timeout=30)
print("exit:", PROC.returncode)
sys.exit(0 if not problems and not mismatches else 1)
