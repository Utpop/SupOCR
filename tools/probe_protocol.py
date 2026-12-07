"""Protocol edges a stdio MCP server has to survive.

The transport is newline-delimited JSON over stdin. A host can send a malformed frame, a very
large one, or close stdin mid-session. None of those should kill the server or wedge it.

Every read has a timeout: a server that stops answering is the failure this probe is looking
for, so waiting forever would hide it.
"""
import json
import os
import queue
import subprocess
import threading

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-proto")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA
env["PYTHONIOENCODING"] = "utf-8"

p = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)

lines = queue.Queue()


def pump():
    for line in p.stdout:
        lines.put(line)
    lines.put(None)


threading.Thread(target=pump, daemon=True).start()


def send(obj_or_text):
    text = obj_or_text if isinstance(obj_or_text, str) else json.dumps(obj_or_text)
    p.stdin.write(text + chr(10))
    p.stdin.flush()


def expect(label, timeout=8):
    try:
        line = lines.get(timeout=timeout)
    except queue.Empty:
        print("%-32s TIMEOUT after %ss" % (label, timeout))
        return None
    if line is None:
        print("%-32s NO OUTPUT (server exited %s)" % (label, p.poll()))
        return None
    try:
        obj = json.loads(line)
    except json.JSONDecodeError:
        print("%-32s NON-JSON: %r" % (label, line[:100]))
        return None
    if "error" in obj:
        print("%-32s ERROR %s: %s" % (label, obj["error"].get("code"), str(obj["error"].get("message"))[:80]))
    else:
        print("%-32s OK" % label)
    return obj


def expect_silence(label, seconds=1.0):
    try:
        line = lines.get(timeout=seconds)
    except queue.Empty:
        print("%-32s silent (correct)" % label)
        return
    print("%-32s UNEXPECTED REPLY: %r" % (label, line[:100]))


send({"jsonrpc": "2.0", "id": 1, "method": "initialize"})
expect("initialize")
send({"jsonrpc": "2.0", "method": "notifications/initialized"})

send("this is not json")
expect("garbage frame")

send("[1,2,3]")
expect("batch array frame")

send({"jsonrpc": "2.0", "id": 4, "method": "nope"})
expect("unknown method")

send(chr(10) * 3)
expect_silence("blank lines")

send({"jsonrpc": "2.0", "id": 5, "method": "ping"})
expect("ping after blank lines")

send({"jsonrpc": "2.0", "id": 6, "method": "ping", "params": {"pad": "x" * (2 * 1024 * 1024)}})
expect("2 MB frame", timeout=20)

send({"jsonrpc": "2.0", "id": 7, "method": "tools/list"})
r = expect("tools/list after abuse")
if r:
    print("%-32s %d tools" % ("  tool count", len(r["result"]["tools"])))

p.stdin.close()
try:
    p.wait(timeout=20)
    print("%-32s exit=%s" % ("stdin closed", p.returncode))
except subprocess.TimeoutExpired:
    print("%-32s still running after 20s" % "stdin closed")
    p.kill()
