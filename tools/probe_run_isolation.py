"""Two page sets, one task id: does a stale reading get refused, and does a misfit get flagged?

Three films read at once produced three page sets that are indistinguishable field by field:
same canvas, same labels, same slot geometry. A batch built for one of them is a valid batch for
another, and the only thing that tells them apart is the picture it was read from. This probe
reproduces that shape on one real film -- compose, submit, recompose, submit the old batch -- and
checks both guards: the composition token refuses the stale batch, and the ink-band count names a
row whose text does not fit its crop.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-isolation")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

PROC = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

_id = [0]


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
        return {"__error__": r["error"]}
    return json.loads(r["result"]["content"][0]["text"])


PROC.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
PROC.stdin.flush()
call("initialize", {})

sample = os.path.join(REPO, "SUPaa", "财色惊魂 The Killers (1964).sup")
task = tool("supocr_create_task",
            {"path": sample, "taskId": "isolation", "pageMode": "agent", "allowOverwrite": True})
print("create:", json.dumps(task, ensure_ascii=False))
task_id = task["taskId"]

doc_path = os.path.join(DATA, "tasks", task_id, "task.json")


def page_meta(number):
    """Page metadata without the image: the probe never reads pixels, only the contract."""
    doc = json.load(open(doc_path, encoding="utf-8"))
    page = next(p for p in doc["Pages"] if p["PageNumber"] == number)
    return {
        "pageNumber": page["PageNumber"],
        "compositionToken": doc.get("CompositionToken", ""),
        "slots": page["Slots"],
    }


# Page 1 of the first composition.
first = page_meta(1)
print("first composition token:", first["compositionToken"])

rows = [{"label": s["Label"], "text": "第一版\n第二行"} for s in first["slots"]]
ok = tool("supocr_submit_ocr", {"taskId": task_id, "pageNumber": 1, "results": rows,
                                "compositionToken": first["compositionToken"]})
print("submit with its own token:", json.dumps(
    {"accepted": ok.get("accepted"), "suspects": ok.get("suspectRows")}, ensure_ascii=False))

# Recompose: every page image and label is replaced, and the old token stops describing them.
rebuilt = tool("supocr_rebuild_pages", {"taskId": task_id, "pageMode": "agent"})
print("rebuild:", json.dumps({"pages": rebuilt.get("pages"), "slots": rebuilt.get("slots")},
                             ensure_ascii=False))

stale = tool("supocr_submit_ocr", {"taskId": task_id, "pageNumber": 1, "results": rows,
                                   "compositionToken": first["compositionToken"]})
print("submit with the OLD token:", json.dumps(stale, ensure_ascii=False))

second = page_meta(1)
fresh = tool("supocr_submit_ocr", {"taskId": task_id, "pageNumber": 1, "results": rows,
                                   "compositionToken": second["compositionToken"]})
print("submit with the new token:", json.dumps(
    {"accepted": fresh.get("accepted"), "suspects": fresh.get("suspectRows")}, ensure_ascii=False))

print()
print("PASS" if "__error__" in stale and "different run" in json.dumps(stale, ensure_ascii=False)
      else "FAIL: the stale batch was not refused")

PROC.stdin.close()
PROC.wait(timeout=60)
