"""A real proof of the direct OCR channel against a shape-accurate mock.

The mock cannot invent boxes: it is told the target page's slot bands, and answers with one
text line per band. If the client maps a box to the wrong slot, the text lines up on the
wrong event and this driver says so. That mapping is the only part of the channel that a
plumbing test cannot cover, because a stub with arbitrary boxes would pass either way.
"""
import json
import os
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-direct")
os.makedirs(DATA, exist_ok=True)

env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8811
ENDPOINT = "http://127.0.0.1:%d/v1/tools/ocr" % PORT

proc = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

next_id = [0]


def send(method, params=None):
    frame = {"jsonrpc": "2.0", "method": method}
    if params is not None:
        frame["params"] = params
    proc.stdin.write(json.dumps(frame) + "\n")
    proc.stdin.flush()


def call(method, params=None):
    next_id[0] += 1
    frame = {"jsonrpc": "2.0", "id": next_id[0], "method": method}
    if params is not None:
        frame["params"] = params
    proc.stdin.write(json.dumps(frame) + "\n")
    proc.stdin.flush()
    line = proc.stdout.readline()
    if not line:
        raise SystemExit("server died: " + proc.stderr.read()[-2000:])
    return json.loads(line)


def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        return {"__error__": r["error"]}
    content = r["result"]["content"]
    return json.loads(content[0]["text"]) if content[0]["type"] == "text" else content


def page_geometry(task_id, page_number):
    """Reads the slot bands straight out of the task document on disk.

    Reaching into the store is deliberate: the point of the test is to answer with the
    geometry the client itself believes in, so that a mapping bug shows up as mismatched
    text rather than as a mock that happens to agree with the bug.
    """
    path = os.path.join(DATA, "tasks", task_id, "task.json")
    doc = json.load(open(path, encoding="utf-8"))
    page = next(p for p in doc["Pages"] if p["PageNumber"] == page_number)

    slots = []
    for s in page["Slots"]:
        slots.append({"label": s["Label"], "top": s["TopPx"], "bottom": s["BottomPx"]})
    return {"height": page["Height"], "slots": slots}, page


import urllib.request


def set_page(geometry):
    req = urllib.request.Request(
        "http://127.0.0.1:%d/page" % PORT,
        data=json.dumps(geometry).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST")
    urllib.request.urlopen(req, timeout=10).read()


print("init:", json.dumps(call("initialize", {})["result"]["serverInfo"]))
send("notifications/initialized")

sample = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")
created = tool("supocr_create_task",
               {"path": sample, "taskId": "direct-doc", "pageMode": "document", "allowOverwrite": True})
print("create:", json.dumps(created, ensure_ascii=False))
task_id = created["taskId"]

print("--- no key: must refuse without calling ---")
print(json.dumps(tool("supocr_run_direct_api", {"taskId": task_id, "provider": "deepseek"}), ensure_ascii=False))

geometry, page = page_geometry(task_id, 1)
set_page(geometry)
print("page 1: %dx%d, %d slots, first band %d..%d"
      % (page["Width"], page["Height"], len(geometry["slots"]),
         geometry["slots"][0]["top"], geometry["slots"][0]["bottom"]))

res = tool("supocr_run_direct_api", {
    "taskId": task_id,
    "provider": "deepseek",
    "apiKey": "test-key",
    "endpoint": ENDPOINT,
    "limitPages": 1,
})
print("run:", json.dumps(res, ensure_ascii=False))

# Every label on the page must carry text, and the text must be the one the mock emitted
# for that label. A shifted mapping would put "#002 文本" on #001's event.
label_to_event = {s["Label"]: s["EventId"] for s in page["Slots"]}
doc = json.load(open(os.path.join(DATA, "tasks", task_id, "task.json"), encoding="utf-8"))
ocr = doc["Ocr"]

mismatched = []
for label, event_id in label_to_event.items():
    got = ocr.get(event_id, {}).get("Text")
    want = "%s 文本" % label
    if got != want:
        mismatched.append((label, got, want))

print("labels:", len(label_to_event), "filled:", len(ocr), "mismatched:", len(mismatched))
for row in mismatched[:5]:
    print("  MISMATCH", row)

print("status:", json.dumps({k: tool("supocr_get_status", {"taskId": task_id})[k]
                              for k in ("pages", "pendingPages", "submittedPages", "ocrResults")}, ensure_ascii=False))

# A page already submitted must not be read again: on a billed endpoint that is a repeat
# charge for text that already exists.
geometry2, page2 = page_geometry(task_id, 2)
set_page(geometry2)
again = tool("supocr_run_direct_api", {
    "taskId": task_id,
    "provider": "deepseek",
    "apiKey": "test-key",
    "endpoint": ENDPOINT,
    "limitPages": 1,
})
print("next page:", json.dumps(again, ensure_ascii=False))

proc.stdin.close()
proc.wait(timeout=30)
stats = urllib.request.urlopen("http://127.0.0.1:%d/stats" % PORT, timeout=10).read().decode()
print("mock stats:", stats)
print("exit:", proc.returncode)
