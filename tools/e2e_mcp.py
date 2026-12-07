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

# The .e2e-data store is this script's own scratch space and survives between runs, so a
# second run would hit the re-import guard and stop at the first assertion. Overwriting is
# correct here precisely because nothing in it is worth keeping; probe_reimport.py is the
# script that checks the guard itself and deliberately omits the flag.
created = tool("supocr_create_task",
               {"path": sample, "taskId": "e2e-doc", "pageMode": "document", "allowOverwrite": True})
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
exp = tool("supocr_export_srt", {"taskId": task_id, "outputPath": out_srt, "allowOverwrite": True})
print("export:", json.dumps(exp, ensure_ascii=False))
print("srt file head:", open(out_srt, encoding="utf-8").read().splitlines()[:8])


# --- rebuild: 40-slot task -> agent mode, text must survive -------------------
before = tool("supocr_get_status", {"taskId": task_id})
print("before rebuild:", json.dumps({k: before[k] for k in ("pages", "ocrResults", "confirmed", "manualDecisions")}, ensure_ascii=False))

rb = tool("supocr_rebuild_pages", {"taskId": task_id, "pageMode": "agent"})
print("rebuild:", json.dumps(rb, ensure_ascii=False))

after = tool("supocr_get_status", {"taskId": task_id})
print("after rebuild:", json.dumps({k: after[k] for k in ("pages", "ocrResults", "confirmed", "manualDecisions", "pendingPages")}, ensure_ascii=False))

page2 = tool("supocr_get_page", {"taskId": task_id})
meta2 = page2[0] if isinstance(page2, list) else page2
print("rebuilt page:", meta2["pageNumber"], meta2["width"], "x", meta2["height"], "labels", len(meta2["labels"]))

# --- delete ---------------------------------------------------------------
print("delete:", json.dumps(tool("supocr_delete_task", {"taskId": "no-such-task"}), ensure_ascii=False))
print("tasks after:", json.dumps(tool("supocr_list_tasks", {}), ensure_ascii=False)[:200])

# --- strict export refuses unreviewed rows --------------------------------
created2 = tool("supocr_create_task",
                 {"path": sample, "taskId": "e2e-strict", "pageMode": "document", "allowOverwrite": True})
page3 = tool("supocr_get_page", {"taskId": created2["taskId"]})
meta3 = page3[0] if isinstance(page3, list) else page3
rows3 = [{"label": k, "text": "严格测试 " + k} for k in meta3["labels"]]
tool("supocr_submit_ocr", {"taskId": created2["taskId"], "pageNumber": meta3["pageNumber"], "results": rows3})

strict = tool("supocr_export_srt", {"taskId": created2["taskId"],
    "outputPath": os.path.join(DATA, "strict.srt"), "allowUnconfirmed": False})
print("strict export:", json.dumps(strict, ensure_ascii=False))

loose = tool("supocr_export_srt", {"taskId": created2["taskId"],
    "outputPath": os.path.join(DATA, "loose.srt"), "allowUnconfirmed": True})
print("loose export:", json.dumps(loose, ensure_ascii=False))

print("delete ok:", json.dumps(tool("supocr_delete_task", {"taskId": created2["taskId"]}), ensure_ascii=False))

print("tasks:", json.dumps(tool("supocr_list_tasks", {}), ensure_ascii=False)[:500])

proc.stdin.close()
proc.wait(timeout=30)
print("exit:", proc.returncode)
err = proc.stderr.read()
print("stderr tail:", err[-400:] if err else "(none)")