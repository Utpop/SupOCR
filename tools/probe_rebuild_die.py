"""A rebuild that dies while composing.

The dangerous window is between "old document snapshotted" and "text restored": CreateTask
has already replaced task.json by then. This makes the composition itself fail by removing
write access to the pages directory, which CreateTask needs to write the page images.
"""
import json
import os
import shutil
import stat
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-rebuilddie")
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

src_dir = os.path.join(DATA, "sources")
os.makedirs(src_dir, exist_ok=True)
src = os.path.join(src_dir, "film.sup")
shutil.copy(os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup"), src)

tool("supocr_create_task", {"path": src, "taskId": "rd", "pageMode": "document"})
page = tool("supocr_get_page", {"taskId": "rd"})
rows = [{"label": k, "text": "已识别 " + k} for k in page["labels"]]
tool("supocr_submit_ocr", {"taskId": "rd", "pageNumber": page["pageNumber"],
                           "results": rows, "engineName": "probe"})

doc_path = os.path.join(DATA, "tasks", "rd", "task.json")
before = json.load(open(doc_path, encoding="utf-8"))
print("before: ocr=%d pages=%d layout=%s" % (len(before["Ocr"]), len(before["Pages"]), before["LayoutKey"]))

# Replace the pages directory with a file of the same name: CreateTask cannot write into it.
pages_dir = os.path.join(DATA, "tasks", "rd", "pages")
for name in os.listdir(pages_dir):
    os.remove(os.path.join(pages_dir, name))
os.rmdir(pages_dir)
open(pages_dir, "w", encoding="utf-8").write("not a directory")

result = tool("supocr_rebuild_pages", {"taskId": "rd", "pageMode": "compact"})
print("rebuild:", json.dumps(result, ensure_ascii=False)[:180])

after = json.load(open(doc_path, encoding="utf-8"))
print("after: ocr=%d pages=%d layout=%s" % (len(after["Ocr"]), len(after["Pages"]), after["LayoutKey"]))
print("text preserved:", len(after["Ocr"]) == len(before["Ocr"]))
print("leftover backups:", [f for f in os.listdir(os.path.dirname(doc_path)) if "before-rebuild" in f])

# Clean up so the directory is usable again.
os.remove(pages_dir)
os.makedirs(pages_dir, exist_ok=True)

p.stdin.close()
p.wait(timeout=30)
