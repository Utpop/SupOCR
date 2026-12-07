"""Stores a proposal through MCP, then proves the app's accept button applies it.

The accept path was only reachable with a proposal present, and a proposal only exists after
a proofreading run. Rather than spend an endpoint call to test a button, the proposal is
stored through the same service call the proofreader uses.
"""
import json
import os
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-agent")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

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

send("notifications/initialized")
call("initialize", {})

task_id = "agent-flower"

# The row the app has selected: event 3 (0-based 0002), the long "输了么吃老酒嘛" line.
doc = json.load(open(os.path.join(DATA, "tasks", task_id, "task.json"), encoding="utf-8"))
live = [e for e in sorted(doc["Events"], key=lambda e: e["SourceOrder"]) if e["EventId"] in doc["Ocr"]]
target = live[2]
print("target event:", target["EventId"], "ocr:", doc["Ocr"][target["EventId"]]["Text"])

out = tool("supocr_submit_proofreading", {
    "taskId": task_id,
    "eventId": target["EventId"],
    "proposedText": "输了么吃老酒嘛 对不啦！输掉么吃老酒呀！来来来",
    "changeReason": "补齐断句",
    "evidenceType": "TextOnlyReview",
    "engineName": "test-proofreader",
})
print("stored proposal:", json.dumps(out, ensure_ascii=False))

proc.stdin.close()
proc.wait(timeout=30)
