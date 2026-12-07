"""Wrong argument types, missing arguments, unknown tools.

An MCP server that answers a type error with a silent default is worse than one that refuses:
an agent passing "5" instead of 5 would quietly run with the default page budget, or with
regionIndex 0, and nobody would know.
"""
import json
import os
import subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-args")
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

def show(label, method, params):
    r = call(method, params)
    if "error" in r:
        print("%-38s ERROR %s: %s" % (label, r["error"].get("code"), str(r["error"].get("message"))[:110]))
        return
    content = r["result"]["content"]
    print("%-38s OK    %s" % (label, str(content[0]["text"])[:110].replace(chr(10), " ")))

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

sample = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")

show("unknown tool", "tools/call", {"name": "supocr_nope", "arguments": {}})
show("missing required arg", "tools/call", {"name": "supocr_get_page", "arguments": {}})
show("create with pageMode number", "tools/call",
     {"name": "supocr_create_task", "arguments": {"path": sample, "pageMode": 40, "taskId": "a1"}})
show("create with taskId number", "tools/call",
     {"name": "supocr_create_task", "arguments": {"path": sample, "taskId": 12345}})
show("create ok", "tools/call",
     {"name": "supocr_create_task", "arguments": {"path": sample, "taskId": "a2", "pageMode": "document"}})
show("get_page string pageNumber", "tools/call",
     {"name": "supocr_get_page", "arguments": {"taskId": "a2", "pageNumber": "1"}})
show("get_page boolean pageNumber", "tools/call",
     {"name": "supocr_get_page", "arguments": {"taskId": "a2", "pageNumber": True}})
show("get_page real number pageNumber", "tools/call",
     {"name": "supocr_get_page", "arguments": {"taskId": "a2", "pageNumber": 1}})
show("submit_ocr with string results", "tools/call",
     {"name": "supocr_submit_ocr", "arguments": {"taskId": "a2", "pageNumber": 1, "results": "x"}})
show("status of missing task", "tools/call", {"name": "supocr_get_status", "arguments": {"taskId": "nope"}})
show("inspect nonexistent file", "tools/call",
     {"name": "supocr_inspect_sup", "arguments": {"path": os.path.join(REPO, "nope.sup")}})
show("inspect a directory", "tools/call",
     {"name": "supocr_inspect_sup", "arguments": {"path": os.path.join(REPO, "SUPaa")}})
show("create with a .txt file", "tools/call",
     {"name": "supocr_create_task", "arguments": {"path": os.path.join(REPO, "README.md")}})
show("export preview", "tools/call",
     {"name": "supocr_export_srt", "arguments": {"taskId": "a2", "preview": True}})

p.stdin.close()
p.wait(timeout=30)
