"""Re-importing a file over an existing task.

Opening the same SUP twice is a normal mistake: the picker does not remember what is already
in the store, and the task id is derived from the source path, so the second import lands on
the first one. If that silently discards recognised text, hours of work disappear with one
click.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-reimport")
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

sample = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")
first = tool("supocr_create_task", {"path": sample, "taskId": "imp", "pageMode": "document"})
print("first import:", json.dumps(first, ensure_ascii=False))

page = tool("supocr_get_page", {"taskId": "imp"})
rows = [{"label": k, "text": "第一次识别的文本 " + k} for k in page["labels"]]
tool("supocr_submit_ocr", {"taskId": "imp", "pageNumber": page["pageNumber"],
                           "results": rows, "engineName": "first"})
tool("supocr_update_subtitle", {"taskId": "imp", "eventId": list(page["labels"].values())[0],
                                "decision": "edit", "text": "人工定稿"})

before = tool("supocr_get_status", {"taskId": "imp"})
print("before second import:", json.dumps({k: before[k] for k in
      ("pages", "ocrResults", "confirmed", "manualDecisions")}, ensure_ascii=False))

again = tool("supocr_create_task", {"path": sample, "taskId": "imp", "pageMode": "agent"})
print("second import refused:", json.dumps(again, ensure_ascii=False))

forced = tool("supocr_create_task", {"path": sample, "taskId": "imp", "pageMode": "agent",
                                     "allowOverwrite": True})
print("forced import allowed:", json.dumps(forced, ensure_ascii=False))

after = tool("supocr_get_status", {"taskId": "imp"})
print("after second import:", json.dumps({k: after[k] for k in
      ("pages", "ocrResults", "confirmed", "manualDecisions")}, ensure_ascii=False))

p.stdin.close()
p.wait(timeout=30)
