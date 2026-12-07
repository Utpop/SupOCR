"""Fetches pages from the MCP server and saves the image blocks, so a vision agent can read them.

This exists because the agent channel is the product's main path and it cannot be unit
tested: the only way to know a page is legible is to look at it.
"""
import base64
import json
import os
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-agent")
OUT = os.path.join(REPO, "tools", "agent-pages")
os.makedirs(DATA, exist_ok=True)
os.makedirs(OUT, exist_ok=True)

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


def blocks(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        raise SystemExit(json.dumps(r["error"], ensure_ascii=False))
    return r["result"]["content"]


def tool(name, args):
    content = blocks(name, args)
    return json.loads(content[0]["text"]) if content[0]["type"] == "text" else content


send("notifications/initialized")
call("initialize", {})

sample = os.path.join(REPO, "SUPaa", "海上花 (1998).sup")
created = tool("supocr_create_task",
               {"path": sample, "taskId": "agent-flower", "pageMode": "agent", "allowOverwrite": True})
print("create:", json.dumps(created, ensure_ascii=False))
task_id = created["taskId"]

wanted = [int(x) for x in sys.argv[1:]] or [1, 2]

for page_number in wanted:
    content = blocks("supocr_get_page", {"taskId": task_id, "pageNumber": page_number})
    meta = json.loads(content[0]["text"])
    image = next(c for c in content if c["type"] == "image")

    path = os.path.join(OUT, "page_%03d.png" % page_number)
    with open(path, "wb") as f:
        f.write(base64.b64decode(image["data"]))

    print("page %d -> %s (%dx%d, %d labels)"
          % (page_number, path, meta["width"], meta["height"], len(meta["labels"])))
    print("   labels:", ", ".join(meta["labels"]))

proc.stdin.close()
proc.wait(timeout=30)
