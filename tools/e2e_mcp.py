import json, os, subprocess, sys, time

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-data")
os.makedirs(DATA, exist_ok=True)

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
        return None, r["error"]
    return r["result"]["content"], None

def tool(name, args):
    content, err = blocks(name, args)
    if err is not None:
        return {"__error__": err}
    if content[0]["type"] == "text":
        return json.loads(content[0]["text"])
    return content

print("init:", json.dumps(call("initialize", {})["result"]["serverInfo"]))
send("notifications/initialized")

tl = call("tools/list")["result"]["tools"]
print("tools:", len(tl))

sample = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")

created = tool("supocr_create_task", {"path": sample, "taskId": "e2e-doc", "pageMode": "document"})
print("create(document):", json.dumps(created, ensure_ascii=False))
task_id = created["taskId"]

content, _ = blocks("supocr_get_page", {"taskId": task_id})
meta = json.loads(content[0]["text"])
print("blocks:", [c["type"] for c in content],
      "| image bytes:", len(content[1]["data"]) if len(content) > 1 else 0)
print("page:", meta.get("pageNumber"), "size", meta.get("width"), "x", meta.get("height"),
      "labels", len(meta.get("labels", {})))

labels = list(meta["labels"])
rows = [{"label": k, "text": "测试字幕 " + k} for k in labels]
print("submit:", json.dumps(tool("supocr_submit_ocr",
      {"taskId": task_id, "pageNumber": meta["pageNumber"], "results": rows}), ensure_ascii=False))

print("status:", json.dumps(tool("supocr_get_status", {"taskId": task_id}), ensure_ascii=False))

items = tool("supocr_get_review_items", {"taskId": task_id, "limit": 3})
print("review:", json.dumps({k: items[k] for k in ("total", "returned", "confirmed", "pending")}, ensure_ascii=False))
print("first row:", json.dumps(items["items"][0], ensure_ascii=False))

prev = tool("supocr_export_srt", {"taskId": task_id, "preview": True})
print("srt head:", prev["srt"].splitlines()[:8])

print("unknown label:", json.dumps(tool("supocr_submit_ocr",
      {"taskId": task_id, "pageNumber": meta["pageNumber"],
       "results": [{"label": "#999", "text": "x"}]}), ensure_ascii=False))

print("no key:", json.dumps(tool("supocr_run_direct_api", {"taskId": task_id, "provider": "deepseek"}), ensure_ascii=False))
print("bad mode:", json.dumps(tool("supocr_create_task", {"path": sample, "taskId": "zz", "pageMode": "nope"}), ensure_ascii=False))

# Human decision path: accept one row by editing it, then export to a file.
first_event = items["items"][0]["eventId"]
print("decide:", json.dumps(tool("supocr_update_subtitle",
      {"taskId": task_id, "eventId": first_event, "decision": "edit", "text": "人工确认文本"}), ensure_ascii=False))

out_srt = os.path.join(DATA, "e2e.srt")
exp = tool("supocr_export_srt", {"taskId": task_id, "outputPath": out_srt})
print("export:", json.dumps(exp, ensure_ascii=False))
print("srt file head:", open(out_srt, encoding="utf-8").read().splitlines()[:8])

print("tasks:", json.dumps(tool("supocr_list_tasks", {}), ensure_ascii=False)[:500])

proc.stdin.close()
proc.wait(timeout=30)
print("exit:", proc.returncode)
err = proc.stderr.read()
print("stderr tail:", err[-400:] if err else "(none)")
