"""Rebuild a real task and confirm every stored row survives, including second blocks.

Rebuild is the risky operation in this product: it deletes and recomposes every page while
the OCR rows, proposals and human decisions have to survive unchanged. A row lost here is
lost silently.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-rebuild")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

p = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

counter = [0]

def call(method, params=None):
    counter[0] += 1
    frame = {"jsonrpc": "2.0", "id": counter[0], "method": method}
    if params is not None:
        frame["params"] = params
    p.stdin.write(json.dumps(frame) + chr(10))
    p.stdin.flush()
    line = p.stdout.readline()
    if not line:
        raise SystemExit("server died: " + p.stderr.read()[-2000:])
    return json.loads(line)

def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        raise SystemExit(name + " failed: " + json.dumps(r["error"], ensure_ascii=False))
    return json.loads(r["result"]["content"][0]["text"])

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

sample = os.path.join("SUPaa", "怒火救援 Man on Fire (2004).sup")
created = tool("supocr_create_task", {"path": os.path.join(REPO, sample),
                                       "taskId": "rb", "pageMode": "document", "allowOverwrite": True})
print("create:", json.dumps(created, ensure_ascii=False))

doc_path = os.path.join(DATA, "tasks", "rb", "task.json")

# Find a page holding a two-block event and submit both of its labels.
while True:
    meta = tool("supocr_get_page", {"taskId": "rb"})
    if meta.get("done"):
        raise SystemExit("no two-block page found in the first pass")
    doc = json.load(open(doc_path, encoding="utf-8"))
    page = next(pg for pg in doc["Pages"] if pg["PageNumber"] == meta["pageNumber"])
    by_event = {}
    for slot in page["Slots"]:
        by_event.setdefault(slot["EventId"], []).append(slot)
    multi = {k: v for k, v in by_event.items() if len(v) > 1}
    if not multi:
        continue
    event_id, slots = next(iter(multi.items()))
    rows = [{"label": s["Label"], "text": "块%d文本" % s["RegionIndex"]} for s in slots]
    tool("supocr_submit_ocr", {"taskId": "rb", "pageNumber": meta["pageNumber"],
                               "results": rows, "engineName": "rebuild-probe"})
    print("submitted %d rows for event %s" % (len(rows), event_id))
    break

before = json.load(open(doc_path, encoding="utf-8"))["Ocr"]
before_rows = {k: v["Text"] for k, v in before.items()}
print("rows before rebuild:", len(before_rows))

# A human decision on the FIRST block only: the second must stay undecided.
keys = sorted(k for k, v in before.items() if v["EventId"] == event_id)
tool("supocr_update_subtitle", {"taskId": "rb", "eventId": event_id, "regionIndex": 0,
                                "decision": "edit", "text": "人工确认的顶部"})
print("decided:", keys[0])

rebuilt = tool("supocr_rebuild_pages", {"taskId": "rb", "pageMode": "compact"})
print("rebuild:", json.dumps(rebuilt, ensure_ascii=False))

after_doc = json.load(open(doc_path, encoding="utf-8"))
after = after_doc["Ocr"]
after_rows = {k: v["Text"] for k, v in after.items()}

print("rows after rebuild:", len(after_rows))
print("text preserved:", before_rows == after_rows)
print("manual keys:", list(after_doc["Manual"].keys()))
print("manual text:", [m["FinalText"] for m in after_doc["Manual"].values()])
print("page size:", after_doc["Pages"][0]["Width"], "x", after_doc["Pages"][0]["Height"])

review = tool("supocr_get_review_items", {"taskId": "rb", "limit": 500})
rows_for_event = [i for i in review["items"] if i["eventId"] == event_id]
print("review rows for the event:", [(r["regionIndex"], r["state"]) for r in rows_for_event])

p.stdin.close()
p.wait(timeout=30)
