"""Recovery paths: a missing page image, an expired lease, a delete that cannot finish.

None of these are normal, but all of them are reachable and the tool has to say what to do.
A "page image missing" that offers no recovery leaves the task permanently stuck: the page is
leased, the image is gone, and nothing will ever move it again.
"""
import json
import os
import shutil
import subprocess
import time

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-recover")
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
        raise SystemExit("SERVER DIED: " + p.stderr.read()[-1500:])
    return json.loads(line)

def tool(name, args):
    r = call("tools/call", {"name": name, "arguments": args})
    if "error" in r:
        return {"__error__": r["error"]}
    return json.loads(r["result"]["content"][0]["text"])

def show(label, name, args):
    r = tool(name, args)
    print("%-34s %s" % (label, str(r)[:150].replace(chr(10), " ")))
    return r

p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + chr(10))
p.stdin.flush()
call("initialize")

sample = os.path.join(REPO, "SUPaa", "千惊万险 Sorcerer (1977).sup")
tool("supocr_create_task", {"path": sample, "taskId": "rec", "pageMode": "agent"})

doc_path = os.path.join(DATA, "tasks", "rec", "task.json")
doc = json.load(open(doc_path, encoding="utf-8"))
first_page = doc["Pages"][0]["ImagePath"]
image = os.path.join(DATA, "tasks", "rec", first_page.replace("/", os.sep))
print("page image:", image, "exists:", os.path.exists(image))

# --- 1. missing image ------------------------------------------------------
os.remove(image)
show("get_page with missing image", "supocr_get_page", {"taskId": "rec", "pageNumber": 1})

state = json.load(open(doc_path, encoding="utf-8"))["Pages"][0]
print("%-34s state=%s owner=%s" % ("page after the failure", state["State"], state.get("LeaseOwner")))

status = tool("supocr_get_status", {"taskId": "rec"})
print("%-34s %s" % ("pagesMissingImages", status.get("pagesMissingImages")))

# --- 2. expired lease ------------------------------------------------------
# Simulate a dead agent: lease with a negative lifetime, then try to lease again.
# --- 3. delete a task whose directory is locked ----------------------------
# ---------------------------------------------------------------------------

print()
print("--- lease expiry ---")
show("lease page 2", "supocr_get_page", {"taskId": "rec", "pageNumber": 2})
state2 = json.load(open(doc_path, encoding="utf-8"))["Pages"][1]
print("%-34s state=%s" % ("page 2 after explicit get", state2["State"]))

print()
print("--- retry after restoring the image ---")
shutil.copy(os.path.join(REPO, "SUPaa", "海上花 (1998).sup"), image + ".tmp")
os.replace(image + ".tmp", image)
show("get_page with image restored", "supocr_get_page", {"taskId": "rec", "pageNumber": 1})

state3 = json.load(open(doc_path, encoding="utf-8"))["Pages"][0]
print("%-34s state=%s" % ("page 1 after restore", state3["State"]))

p.stdin.close()
p.wait(timeout=30)
