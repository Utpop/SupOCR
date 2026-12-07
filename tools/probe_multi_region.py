"""Finds an event that carries more than one visual region and submits both labels.

A single subtitle event can hold a top note and a bottom line as separate objects. They are
split into separate regions so OCR sees them separately -- but if storage keys the result by
event id alone, the second region silently overwrites the first and one line of the subtitle
disappears.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-multi")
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
        raise SystemExit("server died: " + PROC.stderr.read()[-2000:])
    return json.loads(line)

def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        raise SystemExit(json.dumps(r["error"], ensure_ascii=False))
    return r["result"]["content"]

send("notifications/initialized")
call("initialize", {})

sample = os.path.join(REPO, "SUPaa", "怒火救援 Man on Fire (2004).sup")
created = json.loads(tool("supocr_create_task",
    {"path": sample, "taskId": "multi", "pageMode": "document",
     "allowOverwrite": True})[0]["text"])["taskId"]

# Walk pages until one holds two slots for the same event.
doc_path = os.path.join(DATA, "tasks", created, "task.json")

while True:
    meta = json.loads(tool("supocr_get_page", {"taskId": created})[0]["text"])
    if meta.get("done"):
        print("no multi-region page found")
        break

    doc = json.load(open(doc_path, encoding="utf-8"))
    page = next(p for p in doc["Pages"] if p["PageNumber"] == meta["pageNumber"])
    page_number = meta["pageNumber"]

    by_event = {}
    for slot in page["Slots"]:
        by_event.setdefault(slot["EventId"], []).append(slot)

    multi = {k: v for k, v in by_event.items() if len(v) > 1}
    if not multi:
        continue

    event_id, slots = next(iter(multi.items()))
    print("page %d: event %s has %d regions" % (page_number, event_id, len(slots)))

    rows = [{"label": s["Label"], "text": "区域%d的文字" % s["RegionIndex"]} for s in slots]
    print("submitting:", json.dumps(rows, ensure_ascii=False))

    out = json.loads(tool("supocr_submit_ocr", {
        "taskId": created, "pageNumber": page_number, "results": rows,
        "engineName": "probe"})[0]["text"])
    print("submit outcome:", json.dumps(out, ensure_ascii=False))

    check = json.load(open(doc_path, encoding="utf-8"))
    stored = [k for k in check["Ocr"] if check["Ocr"][k]["EventId"] == event_id]
    print("ocr rows for that event:", len(stored), "->",
          json.dumps([check["Ocr"][k]["Text"] for k in sorted(stored)], ensure_ascii=False))

    items = json.loads(tool("supocr_get_review_items", {"taskId": created, "limit": 300})[0]["text"])
    rows = [i for i in items["items"] if i["eventId"] == event_id]
    print("review rows for that event:", len(rows))

    preview = json.loads(tool("supocr_export_srt", {"taskId": created, "preview": True})[0]["text"])["srt"]
    cue = [b for b in preview.split("\n\n") if event_id in b or "区域" in b]
    hit = [b for b in preview.split("\n\n") if "区域0的文字" in b]
    print("exported cue:", json.dumps(hit[0] if hit else "(none)", ensure_ascii=False))

    print("RESULT:", "both kept" if len(stored) == len(slots) else "OVERWRITTEN (bug)")
    break

PROC.stdin.close()
PROC.wait(timeout=30)
