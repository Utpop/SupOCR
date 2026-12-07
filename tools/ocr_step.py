"""One MCP step per invocation, so the agent can interleave vision reads with the server.

The task document on disk is the whole state: a fresh server per step leases from the same
place the last one left off, so nothing has to stay resident between the agent's turns.

  python tools/ocr_step.py create <file> <taskId> <pageMode>
  python tools/ocr_step.py next [count]          -> leases pages, saves PNGs, prints JSON
  python tools/ocr_step.py submit <file.json>    -> [{page, rows:[{label,text}]}]
  python tools/ocr_step.py status
"""
import base64
import json
import os
import subprocess
import sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".ocr-live")
OUT = os.path.join(REPO, "tools", "ocr-pages")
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

# Every step targets one task; a film is reviewed over many agent turns.
TASK_ID = os.environ.get("SUPOCR_TASK", "sweet")


def call(method, params=None):
    next_id[0] += 1
    frame = {"jsonrpc": "2.0", "id": next_id[0], "method": method}
    if params is not None:
        frame["params"] = params
    proc.stdin.write(json.dumps(frame) + "\n")
    proc.stdin.flush()
    line = proc.stdout.readline()
    if not line:
        raise SystemExit("server died: " + proc.stderr.read()[-3000:])
    return json.loads(line)


def blocks(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        return None, r["error"]
    return r["result"]["content"], None


def tool(name, args):
    content, err = blocks(name, args)
    if err is not None:
        return {"__error__": err}
    return json.loads(content[0]["text"]) if content[0]["type"] == "text" else content


call("initialize", {})
proc.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
proc.stdin.flush()

cmd = sys.argv[1]

if cmd == "create":
    path, task_id, mode = sys.argv[2], sys.argv[3], sys.argv[4]
    print(json.dumps(tool("supocr_create_task",
                          {"path": path, "taskId": task_id, "pageMode": mode,
                           "allowOverwrite": True}), ensure_ascii=False))

elif cmd == "next":
    count = int(sys.argv[2]) if len(sys.argv) > 2 else 1
    pages = []
    for _ in range(count):
        content, err = blocks("supocr_get_page", {"taskId": TASK_ID})
        if err is not None:
            pages.append({"error": err})
            break
        meta = json.loads(content[0]["text"])
        image = next(c for c in content if c["type"] == "image")
        out = os.path.join(OUT, "p%03d.png" % meta["pageNumber"])
        with open(out, "wb") as f:
            f.write(base64.b64decode(image["data"]))
        pages.append({"page": meta["pageNumber"], "path": out,
                      "width": meta["width"], "height": meta["height"],
                      "labels": meta["labels"]})
    print(json.dumps(pages, ensure_ascii=False))

elif cmd == "submit":
    payload = json.load(open(sys.argv[2], encoding="utf-8"))
    results = []
    for item in payload:
        r = tool("supocr_submit_ocr",
                 {"taskId": TASK_ID, "pageNumber": item["page"], "results": item["rows"]})
        results.append({"page": item["page"], "result": r})
    print(json.dumps(results, ensure_ascii=False))

elif cmd == "status":
    print(json.dumps(tool("supocr_get_status", {"taskId": TASK_ID}), ensure_ascii=False))

else:
    raise SystemExit("unknown command: " + cmd)

proc.stdin.close()
proc.wait(timeout=60)
