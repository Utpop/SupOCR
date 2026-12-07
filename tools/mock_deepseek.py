"""Mock of DeepSeek's /v1/tools/ocr, driven by the task's own slot geometry.

A stub that answers with invented boxes only proves the HTTP plumbing. To verify the part
that actually matters -- that a box lands on the right slot -- the boxes have to be the ones
a real reader would produce for that page, and the page's slot bands are the only ground
truth available. The driver therefore posts the geometry of the page it is about to send,
and this server answers with one ref/box pair centred inside each band.

Endpoints:
  POST /v1/tools/ocr   the OCR call
  POST /page           {"height": int, "slots": [{"label": str, "top": int, "bottom": int}]}
  GET  /stats          request count and the last request shape
"""
import json
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8811

STATE = {"page": None, "calls": [], "lock": threading.Lock()}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def do_POST(self):
        length = int(self.headers.get("Content-Length", "0"))
        body = self.rfile.read(length)

        if self.path == "/page":
            STATE["page"] = json.loads(body.decode("utf-8"))
            self._send(200, {"ok": True})
            return

        auth = self.headers.get("Authorization", "")
        ctype = self.headers.get("Content-Type", "")

        if not auth.startswith("Bearer "):
            self._send(401, {"error": {"message": "missing bearer"}})
            return

        if "multipart/form-data" not in ctype:
            self._send(400, {"error": {"message": "expected multipart"}})
            return

        normalised = body.replace(b'name="purpose"', b"name=purpose")
        if b"name=purpose" not in normalised:
            self._send(400, {"error": {"message": "missing purpose"}})
            return

        if b"rich_layout_recognition" not in body:
            self._send(400, {"error": {"message": "missing purpose value"}})
            return

        if b"filename=" not in body:
            self._send(400, {"error": {"message": "missing file part"}})
            return

        page = STATE["page"]
        if page is None:
            self._send(409, {"error": {"message": "no page geometry set"}})
            return

        height = int(page["height"])
        parts = []
        for slot in page["slots"]:
            band_top = slot["top"] / height * 1000.0
            band_bottom = slot["bottom"] / height * 1000.0
            # Centre a thin box inside the band, the way a text line sits in its slot.
            span = max(2.0, band_bottom - band_top)
            y1 = int(band_top + span * 0.25)
            y2 = int(band_top + span * 0.75)

            parts.append("<|ref|>%s 文本<|/ref|><|box|>[[80, %d, 920, %d]]<|/box|>"
                         % (slot["label"], y1, y2))

        with STATE["lock"]:
            STATE["calls"].append({"bytes": length, "slots": len(page["slots"])})

        payload = {
            "id": "mock-ocr",
            "object": "ocr.result",
            "purpose": "rich_layout_recognition",
            "page_count": 1,
            "pages": [{"index": 0, "text": "".join(parts), "finish_reason": "stop"}],
            "usage": {"page_count": 1},
        }

        # The live endpoint keepalives with leading newlines; a parser that trims too early
        # has to fail here too.
        self._send(200, payload, prefix="\n\n")

    def do_GET(self):
        if self.path == "/stats":
            self._send(200, {"calls": len(STATE["calls"]), "last": STATE["calls"][-1] if STATE["calls"] else None})
            return
        self._send(404, {"error": {"message": "not found"}})

    def _send(self, code, obj, prefix=""):
        raw = (prefix + json.dumps(obj, ensure_ascii=False)).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def log_message(self, *args):
        pass


server = ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
print("mock deepseek on %d" % PORT, flush=True)
server.serve_forever()
