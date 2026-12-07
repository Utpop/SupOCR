"""Damaged task directories.

A crash, a full disk, or a user poking around can leave a task directory that is missing its
document, holds invalid JSON, or has lost a page image. The tool must say what is wrong and
carry on with the other tasks, not fail to start or silently skip the broken one.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-damaged")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

tasks = os.path.join(DATA, "tasks")
os.makedirs(tasks, exist_ok=True)

# 1. valid task, for a control row
good = os.path.join(tasks, "good")
os.makedirs(good, exist_ok=True)
good_doc = {
    "TaskId": "good", "SourcePath": os.path.join(good, "s.sup"), "WorkDirectory": good,
    "CreatedAt": "2026-01-01T00:00:00+00:00", "VideoWidth": 1920, "VideoHeight": 1080,
    "FrameRate": 23.976, "LayoutKey": "test",
    "Events": [], "Pages": [], "Ocr": {}, "Suggestions": {}, "Manual": {}, "Aliases": {},
}
open(os.path.join(good, "task.json"), "w", encoding="utf-8").write(json.dumps(good_doc))

# 2. invalid JSON
broken = os.path.join(tasks, "broken")
os.makedirs(broken, exist_ok=True)
open(os.path.join(broken, "task.json"), "w", encoding="utf-8").write('{"TaskId": "broken", ')

# 3. empty document
empty = os.path.join(tasks, "emptydoc")
os.makedirs(empty, exist_ok=True)
open(os.path.join(empty, "task.json"), "w", encoding="utf-8").write("")

# 4. a missing page image, but an otherwise valid document
offset = os.path.join(tasks, "missingpage")
os.makedirs(os.path.join(offset, "pages"), exist_ok=True)
doc = dict(good_doc)
doc["TaskId"] = "missingpage"
doc["WorkDirectory"] = offset
doc["SourcePath"] = os.path.join(offset, "s.sup")
doc["Events"] = [{"EventId": "e1", "StartPts": 0, "EndPts": 90000, "SourceOrder": 0,
                  "VideoWidth": 1920, "VideoHeight": 1080}]
doc["Pages"] = [{"PageNumber": 1, "ImagePath": "pages/page_1.png", "ImageHash": "h",
                 "Width": 1920, "Height": 1280,
                 "Slots": [{"Label": "#001", "EventId": "e1", "RegionIndex": 0,
                            "ImageHash": "s", "TopPx": 0, "BottomPx": 90}]}]
open(os.path.join(offset, "task.json"), "w", encoding="utf-8").write(json.dumps(doc))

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
        raise SystemExit("SERVER DIED: " + p.stderr.read()[-1500:])
    return json.loads(line)

def show(label, name, args):
    try:
        r = call("tools/call", {"name": name, "arguments": args})
    except SystemExit as exc:
        print("%-24s DIED: %s" % (label, exc))
        return
    if "error" in r:
        print("%-24s ERROR %s: %s" % (label, r["error"].get("code"), str(r["error"].get("message"))[:100]))
        return
    print("%-24s OK    %s" % (label, str(r["result"]["content"][0]["text"])[:120].replace(chr(10), " ")))

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

show("list_tasks", "supocr_list_tasks", {})
show("list_damaged", "supocr_list_damaged_tasks", {})
show("status good", "supocr_get_status", {"taskId": "good"})
show("status broken json", "supocr_get_status", {"taskId": "broken"})
show("status empty doc", "supocr_get_status", {"taskId": "emptydoc"})
show("page missing image", "supocr_get_page", {"taskId": "missingpage", "pageNumber": 1})
show("delete broken", "supocr_delete_task", {"taskId": "broken"})
show("list after delete", "supocr_list_tasks", {})

p.stdin.close()
p.wait(timeout=30)
print("server exit:", p.returncode)
