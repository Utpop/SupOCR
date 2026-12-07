"""What happens when a reader returns nothing usable for a page.

An empty reply is the most common real failure: the model answered prose instead of the
requested rows, hit an output limit, or simply could not read the page. If the page is still
marked Submitted, the task looks finished while the rows are empty and the SRT silently omits
them.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-empty")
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
tool("supocr_create_task", {"path": sample, "taskId": "empty", "pageMode": "document"})

page = tool("supocr_get_page", {"taskId": "empty"})
number = page["pageNumber"]
labels = page["labels"]

cases = {
    "no rows at all": [],
    "rows with blank text": [{"label": k, "text": "   "} for k in list(labels)[:3]],
    "unknown labels only": [{"label": "#900", "text": "无主文本"}],
}

for name, rows in cases.items():
    out = tool("supocr_submit_ocr", {"taskId": "empty", "pageNumber": number,
                                     "results": rows, "engineName": "empty-probe"})
    status = tool("supocr_get_status", {"taskId": "empty"})
    print("%-24s accepted=%s rejected=%s -> pendingPages=%s ocrResults=%s missingText=%s lowCoverage=%s"
          % (name, out.get("accepted"), out.get("rejectedLabels"),
             status["pendingPages"], status["ocrResults"], status["missingText"],
             len(status.get("lowCoveragePages", []))))

p.stdin.close()
p.wait(timeout=30)
