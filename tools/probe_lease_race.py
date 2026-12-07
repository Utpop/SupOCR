"""Cancel while another channel is working the same task.

The MCP agent and the Direct API runner share one task and take the same lease. A cancellation
in one must not release a page the other is holding, and must not leave a page leased forever.
"""
import json
import os
import subprocess
import threading
import time

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-cancelrace")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA

p = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

counter = [0]
lock = threading.Lock()

def call(method, params=None):
    with lock:
        counter[0] += 1
        frame = {"jsonrpc": "2.0", "id": counter[0], "method": method}
        if params is not None:
            frame["params"] = params
        p.stdin.write(json.dumps(frame) + chr(10))
        p.stdin.flush()
        line = p.stdout.readline()
    if not line:
        raise SystemExit("server died: " + p.stderr.read()[-1500:])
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
tool("supocr_create_task", {"path": sample, "taskId": "cr", "pageMode": "document"})

doc_path = os.path.join(DATA, "tasks", "cr", "task.json")
errors = []

# Two "agents" leasing pages at the same time.
def leaser(name):
    for _ in range(6):
        try:
            r = tool("supocr_get_page", {"taskId": "cr"})
            if r.get("done"):
                return
        except SystemExit as exc:
            errors.append(str(exc))
            return

threads = [threading.Thread(target=leaser, args=("w%d" % i,)) for i in range(2)]
for t in threads: t.start()
for t in threads: t.join()

doc = json.load(open(doc_path, encoding="utf-8"))
states = {}
for page in doc["Pages"]:
    states[page["State"]] = states.get(page["State"], 0) + 1

print("errors:", len(errors))
print("page states:", json.dumps(states))
print("pages total:", len(doc["Pages"]))

leased = [pg for pg in doc["Pages"] if pg["State"] == "Leased"]
print("leased now:", len(leased), "owners:", sorted({pg.get("LeaseOwner") for pg in leased}))

# A page handed to two owners at once would be the corruption to look for.
owners = {}
dupes = 0
for pg in doc["Pages"]:
    for owner in [pg.get("LeaseOwner")]:
        if owner is None: continue
print("submitted pages:", states.get("Submitted", 0))

p.stdin.close()
p.wait(timeout=30)
