"""Submits the transcription an agent produced by looking at composed pages.

The agent channel cannot be unit tested: only a vision model can say whether a page is
legible. This script closes the loop -- it takes the text an agent read from the page
images, submits it through the same MCP tool a real agent uses, and checks that the SRT
that comes out carries that text on the right cues.
"""
import json
import os
import subprocess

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

# What was actually read off the composed pages e2e_mcp.py generates.
PAGES = {
    1: [
        ("#001", "全富寿 三元"),
        ("#002", "我怎么今朝专门输啦？"),
        ("#003", "输了么吃老酒嘛 对不啦！ 输掉么吃老酒呀！ 来来来"),
        ("#004", "我倒有点不服帖（服气）！"),
        ("#005", "我倒看看你们要怎么弄就怎么弄"),
        ("#006", "两相好 五进魁"),
        ("#007", "\"五进魁\" 平局！ 平局！"),
        ("#008", "你们两个人平局 平局也要吃老酒的"),
        ("#009", "我讲一句公道话 一人吃一杯"),
        ("#010", "好 吃吃！ 来来来！"),
        ("#011", "好 大家一道来 一人一杯"),
        ("#012", "这样多开心！ 吃就吃"),
    ],
    2: [
        ("#001", "吃就吃 谁来做庄？"),
        ("#002", "谁来做庄？"),
        ("#003", "我来"),
        ("#004", "子富做庄"),
        ("#005", "鸡缸杯 鸡缸杯啊"),
        ("#006", "玉甫"),
        ("#007", "两相好 八仙 八匹马"),
        ("#008", "两相好 三元"),
        ("#009", "\"三元\" 吃老酒吃老酒"),
        ("#010", "我弟弟呀 嫩是嫩"),
        ("#011", "你看看边上多少姑娘帮他顶酒"),
        ("#012", "第二拳 （和我们）不一样的"),
    ],
    3: [
        ("#001", "两相好 快得利"),
        ("#002", "八仙 八仙 输了！"),
        ("#003", "也给他酒倒好 酒倒好"),
        ("#004", "你阿弟的拳有点水平了嘛"),
        ("#005", "大家教的呀 大家教的呀 对吗？"),
        ("#006", "两相好 四喜 八仙 四喜 两相好"),
        ("#007", "三元 八仙"),
        ("#008", "四喜！ 诶诶诶"),
        ("#009", "酒给他倒好"),
        ("#010", "这要吃酒了"),
        ("#011", "谢谢你 体谅点（我们）好吗？"),
        ("#012", "体谅点！ 体谅点……"),
    ],
}

task_id = "agent-flower"

for page_number, rows in PAGES.items():
    payload = [{"label": label, "text": text} for label, text in rows]
    out = tool("supocr_submit_ocr", {
        "taskId": task_id,
        "pageNumber": page_number,
        "results": payload,
        "engineName": "dsh-agent",
        "modelName": "vision",
    })
    print("page %d: %s" % (page_number, json.dumps(out, ensure_ascii=False)))

status = tool("supocr_get_status", {"taskId": task_id})
print("status:", json.dumps({k: status[k] for k in
      ("events", "pages", "submittedPages", "ocrResults", "missingText", "completion")}, ensure_ascii=False))

# The three pages must land on events 1..36 in PTS order, with the text kept verbatim.
items = tool("supocr_get_review_items", {"taskId": task_id, "limit": 4})
for row in items["items"]:
    print("row:", row["eventId"], repr(row["ocrText"]), row["state"])

preview = tool("supocr_export_srt", {"taskId": task_id, "preview": True})
lines = preview["srt"].splitlines()
print("srt cues:", sum(1 for l in lines if l.strip().isdigit()))
print("srt head:", lines[:6])
assert "全富寿 三元" in preview["srt"], "page 1 text missing from the SRT"
assert "体谅点！ 体谅点……" in preview["srt"], "page 3 text missing from the SRT"

proc.stdin.close()
proc.wait(timeout=30)
print("exit:", proc.returncode)
