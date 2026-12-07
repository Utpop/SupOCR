"""Rebuild that fails partway.

Rebuild replaces the task document with a fresh one and then restores the text. If the
composition throws — the source SUP is gone, the disk is full — the task must not be left
holding an empty document, because that reads to the user as "all my work is gone".
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-rebuildfail")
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
        raise SystemExit("SERVER DIED: " + p.stderr.read()[-1500:])
    return json.loads(line)

def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        return {"__error__": r["error"]}
    return json.loads(r["result"]["content"][0]["text"])

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

# A source file we can delete afterwards.
src_dir = os.path.join(DATA, "sources")
os.makedirs(src_dir, exist_ok=True)
src = os.path.join(src_dir, "film.sup")
import shutil
shutil.copy(os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup"), src)

tool("supocr_create_task", {"path": src, "taskId": "rf", "pageMode": "document"})
page = tool("supocr_get_page", {"taskId": "rf"})
rows = [{"label": k, "text": "已识别 " + k} for k in page["labels"]]
tool("supocr_submit_ocr", {"taskId": "rf", "pageNumber": page["pageNumber"],
                           "results": rows, "engineName": "probe"})

doc_path = os.path.join(DATA, "tasks", "rf", "task.json")
before = json.load(open(doc_path, encoding="utf-8"))
print("before: ocr=%d pages=%d firstPage=%s"
      % (len(before["Ocr"]), len(before["Pages"]), before["Pages"][0]["ImagePath"]))

# Make the composition fail: remove the source the rebuild reads from.
os.remove(src)

result = tool("supocr_rebuild_pages", {"taskId": "rf", "pageMode": "compact"})
print("rebuild refused:", json.dumps(result, ensure_ascii=False)[:160])

after = json.load(open(doc_path, encoding="utf-8"))
print("after: ocr=%d pages=%d firstPage=%s"
      % (len(after["Ocr"]), len(after["Pages"]), after["Pages"][0]["ImagePath"]))
print("text preserved:", len(after["Ocr"]) == len(before["Ocr"]))
print("leftover backups:", [f for f in os.listdir(os.path.dirname(doc_path)) if "before-rebuild" in f])

status = tool("supocr_get_status", {"taskId": "rf"})
print("status:", json.dumps({k: status[k] for k in ("pages", "ocrResults", "pendingPages")}, ensure_ascii=False))

p.stdin.close()
p.wait(timeout=30)
