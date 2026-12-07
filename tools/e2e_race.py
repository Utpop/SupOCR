"""Two processes mutating one task at the same time.

The store serialises access with a per-task lock *inside the process*, and relies on an
atomic replace for consistency across processes. That reasoning is only sound if both sides
read-modify-write quickly; a lost update would silently drop OCR text that was already paid
for. Two MCP servers are started and told to submit different pages of the same task at once.
"""
import json
import os
import subprocess
import sys
import threading

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-race")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"


def start():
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
    return p, tool


first, tool_a = start()
sample = os.path.join(REPO, "SUPaa", "海上花 (1998).sup")
created = tool_a("supocr_create_task",
                 {"path": sample, "taskId": "race", "pageMode": "document", "allowOverwrite": True})
print("create:", json.dumps(created, ensure_ascii=False))

second, tool_b = start()

doc_path = os.path.join(DATA, "tasks", "race", "task.json")
doc = json.load(open(doc_path, encoding="utf-8"))

PAGES = 10
failures = 0

def submit(tool, page_number):
    global failures
    page = next(pg for pg in doc["Pages"] if pg["PageNumber"] == page_number)
    rows = [{"label": s["Label"], "text": "P%d-%s" % (page_number, s["Label"])} for s in page["Slots"]]
    try:
        tool("supocr_submit_ocr", {"taskId": "race", "pageNumber": page_number,
                                   "results": rows, "engineName": "racer"})
    except SystemExit as exc:
        failures += 1
        print("page", page_number, "failed:", exc)


# Two writers, both going at the same time, so the read-modify-write in one process overlaps
# the other's rather than following it.
left = threading.Thread(target=lambda: [submit(tool_a, n) for n in range(1, PAGES + 1, 2)])
right = threading.Thread(target=lambda: [submit(tool_b, n) for n in range(2, PAGES + 1, 2)])
left.start()
right.start()
left.join()
right.join()

after = json.load(open(doc_path, encoding="utf-8"))
expected_events = set()
for page_number in range(1, PAGES + 1):
    page = next(pg for pg in doc["Pages"] if pg["PageNumber"] == page_number)
    for slot in page["Slots"]:
        expected_events.add(slot["EventId"])

stored = {v["EventId"] for v in after["Ocr"].values() if v["EventId"] in expected_events}
missing = expected_events - stored

print("pages submitted:", PAGES, "submit failures:", failures)
print("events expected:", len(expected_events), "stored:", len(stored), "missing:", len(missing))
print("submitted pages recorded:", sum(1 for pg in after["Pages"][:PAGES] if pg["State"] == "Submitted"))

for p in (first, second):
    p.stdin.close()
    p.wait(timeout=30)

sys.exit(1 if missing or failures else 0)
