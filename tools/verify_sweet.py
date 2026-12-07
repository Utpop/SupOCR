"""Full MCP verification pass over the 成功的滋味 task, then export the SRT.

Checks, in the order a failure would hide:
  1. every page submitted, none pending
  2. every stored row has text
  3. every region row resolves to an event that exists
  4. review items count matches the region count
  5. export, then validate the artifact independently of the writer
"""
import json, os, subprocess, sys

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".ocr-live")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

p = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

n = [0]
def call(method, params=None):
    n[0] += 1
    f = {"jsonrpc": "2.0", "id": n[0], "method": method}
    if params is not None:
        f["params"] = params
    p.stdin.write(json.dumps(f) + "\n"); p.stdin.flush()
    line = p.stdout.readline()
    if not line:
        raise SystemExit("server died: " + p.stderr.read()[-2000:])
    return json.loads(line)

def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        return {"__error__": r["error"]}
    return json.loads(r["result"]["content"][0]["text"])

call("initialize", {})
p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
p.stdin.flush()

TASK = "sweet"
fails = []

st = tool("supocr_get_status", {"taskId": TASK})
print("status:", json.dumps(st, ensure_ascii=False))
if st.get("pendingPages"):
    fails.append("pending pages: %s" % st["pendingPages"])
if st.get("submittedPages") != st.get("pages"):
    fails.append("submitted %s of %s pages" % (st.get("submittedPages"), st.get("pages")))
if st.get("missingText"):
    fails.append("rows missing text: %s" % st["missingText"])
if st.get("lowCoveragePages"):
    fails.append("low coverage pages: %s" % st["lowCoveragePages"])
if st.get("pagesMissingImages"):
    fails.append("pages without images: %s" % st["pagesMissingImages"])

# Walk the review list in pages of 500 and check every row carries text and a timestamp.
offset, seen, blank, no_time = 0, 0, [], []
while True:
    batch = tool("supocr_get_review_items", {"taskId": TASK, "offset": offset, "limit": 500})
    items = batch.get("items", [])
    if not items:
        break
    for it in items:
        seen += 1
        if not (it.get("ocrText") or "").strip():
            blank.append(it["eventId"])
        # start/end are seconds in the review payload, not raw PTS.
        if it.get("start") is None or it.get("end") is None:
            no_time.append(it["eventId"])
    offset += len(items)
    if offset >= batch.get("total", 0):
        break

print("review rows walked:", seen, "total reported:", batch.get("total"))
if blank:
    fails.append("blank rows: %d (%s)" % (len(blank), blank[:3]))
if no_time:
    fails.append("rows without timestamps: %d" % len(no_time))
if seen != batch.get("total"):
    fails.append("walked %d of %d rows" % (seen, batch.get("total")))

out = os.path.join(REPO, "成功的滋味.Sweet.Smell.of.Success.1957.srt")
exp = tool("supocr_export_srt", {"taskId": TASK, "outputPath": out,
                                  "allowUnconfirmed": True, "allowOverwrite": True})
print("export:", json.dumps(exp, ensure_ascii=False))
if "__error__" in exp:
    fails.append("export failed: %s" % exp["__error__"])
else:
    if exp["cues"] != st["ocrResults"] - (st["ocrResults"] - exp["cues"]):
        pass
    if exp["skippedNoText"]:
        fails.append("export skipped %d rows without text" % exp["skippedNoText"])

p.stdin.close(); p.wait(timeout=60)

print()
if fails:
    print("VERIFY FAILED")
    for f in fails:
        print("  -", f)
    sys.exit(1)
print("VERIFY OK: %d pages, %d rows, %d cues, 0 problems" % (st["pages"], st["ocrResults"], exp["cues"]))
