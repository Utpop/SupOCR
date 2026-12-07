import json, os, subprocess

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-multi")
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
    return json.loads(p.stdout.readline())

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

r = call("tools/call", {"name": "supocr_export_srt", "arguments": {"taskId": "multi", "preview": True}})
srt = json.loads(r["result"]["content"][0]["text"])["srt"]

cues = [c for c in srt.split(chr(10) + chr(10)) if "区域" in c]
print("cues containing the probe text:", len(cues))
for c in cues[:3]:
    print("---")
    print(c)

p.stdin.close()
p.wait(timeout=30)
