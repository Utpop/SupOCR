"""Non-UTF-8 bytes on the transport.

The reader decodes stdin as UTF-8. A stray byte from a buggy host must produce an error
frame, not an exception that kills the session.
"""
import json
import os
import queue
import subprocess
import threading

REPO = r"C:\Users\LocalAcc\Documents\SUPTOSRT"
DATA = os.path.join(REPO, ".e2e-utf8")
env = dict(os.environ)
env["SUPOCR_DATA"] = DATA

p = subprocess.Popen(
    ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    cwd=REPO, env=env, bufsize=0)

lines = queue.Queue()


def pump():
    for line in p.stdout:
        lines.put(line)
    lines.put(None)


threading.Thread(target=pump, daemon=True).start()


def send_bytes(data):
    p.stdin.write(data)
    p.stdin.flush()


def expect(label, timeout=8):
    try:
        line = lines.get(timeout=timeout)
    except queue.Empty:
        print("%-30s TIMEOUT" % label)
        return None
    if line is None:
        print("%-30s NO OUTPUT (exit %s)" % (label, p.poll()))
        return None
    text = line.decode("utf-8", errors="replace").strip()
    try:
        obj = json.loads(text)
    except json.JSONDecodeError:
        print("%-30s NON-JSON: %r" % (label, text[:90]))
        return None
    if "error" in obj:
        print("%-30s ERROR %s: %s" % (label, obj["error"].get("code"), str(obj["error"].get("message"))[:70]))
    else:
        print("%-30s OK" % label)
    return obj


send_bytes(json.dumps({"jsonrpc": "2.0", "id": 1, "method": "initialize"}).encode() + b"\n")
expect("initialize")
send_bytes(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}).encode() + b"\n")

# A lone continuation byte in an otherwise valid frame.
bad = b'{"jsonrpc":"2.0","id":2,"method":"ping","params":{"x":"\xff\xfe"}}\n'
send_bytes(bad)
expect("invalid UTF-8 in a string")

# A raw invalid byte before the frame.
send_bytes(b"\xff\xfe\n")
expect("raw invalid bytes as a frame")

# The session must still work.
send_bytes(json.dumps({"jsonrpc": "2.0", "id": 4, "method": "tools/list"}).encode() + b"\n")
r = expect("tools/list after invalid bytes")
if r:
    print("%-30s %d tools" % ("  tool count", len(r["result"]["tools"])))

p.stdin.close()
try:
    p.wait(timeout=20)
    print("%-30s exit=%s" % ("stdin closed", p.returncode))
except subprocess.TimeoutExpired:
    print("%-30s still running" % "stdin closed")
    p.kill()
