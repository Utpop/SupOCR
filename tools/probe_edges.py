"""Boundary cases the corpus does not exercise.

A real film's events do not overlap; a damaged stream, a concatenated file, or a merge that
extends an end past the next start does. The export has to stay playable in those cases, or
say clearly that it cannot.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-edges")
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
        return {"__error__": r["error"]}
    return json.loads(r["result"]["content"][0]["text"])

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

task_id = "edges"
store = os.path.join(DATA, "tasks", task_id)
os.makedirs(store, exist_ok=True)

# Hand-written task document: three events, deliberately awkward.
doc = {
    "TaskId": task_id,
    "SourcePath": os.path.join(store, "s.sup"),
    "WorkDirectory": store,
    "CreatedAt": "2026-01-01T00:00:00+00:00",
    "VideoWidth": 1920,
    "VideoHeight": 1080,
    "FrameRate": 23.976,
    "LayoutKey": "test",
    "Events": [
        # normal
        {"EventId": "e1", "StartPts": 0, "EndPts": 90000, "SourceOrder": 0, "VideoWidth": 1920, "VideoHeight": 1080},
        # starts exactly where the previous ended
        {"EventId": "e2", "StartPts": 90000, "EndPts": 180000, "SourceOrder": 1, "VideoWidth": 1920, "VideoHeight": 1080},
        # overlaps the previous by 45 000 ticks (0.5 s)
        {"EventId": "e3", "StartPts": 135000, "EndPts": 270000, "SourceOrder": 2, "VideoWidth": 1920, "VideoHeight": 1080},
        # zero length
        {"EventId": "e4", "StartPts": 300000, "EndPts": 300000, "SourceOrder": 3, "VideoWidth": 1920, "VideoHeight": 1080},
    ],
    "Pages": [],
    "Ocr": {},
    "Suggestions": {},
    "Manual": {},
    "Aliases": {},
}

os.makedirs(os.path.join(store, "pages"), exist_ok=True)
slots = []
page_slots = []
for index, event in enumerate(doc["Events"], start=1):
    label = "#%03d" % index
    slots.append({"Label": label, "EventId": event["EventId"], "RegionIndex": 0,
                  "ImageHash": "h%d" % index, "TopPx": index * 100, "BottomPx": index * 100 + 90})
    doc["Ocr"][event["EventId"]] = {"EventId": event["EventId"], "Text": "第%d条" % index,
                                    "PageNumber": 1, "Label": label, "EngineName": "edge"}

doc["Pages"] = [{"PageNumber": 1, "ImagePath": "pages/page_1.png", "ImageHash": "p1",
                 "Width": 1920, "Height": 1280, "Slots": slots}]

open(os.path.join(store, "task.json"), "w", encoding="utf-8").write(json.dumps(doc, ensure_ascii=False, indent=2))

out_path = os.path.join(DATA, "edges.srt")
result = tool("supocr_export_srt", {"taskId": task_id, "outputPath": out_path,
                                    "allowUnconfirmed": True, "allowOverwrite": True})
print("export:", json.dumps(result, ensure_ascii=False))

print("--- file ---")
print(open(out_path, encoding="utf-8").read())

p.stdin.close()
p.wait(timeout=30)
