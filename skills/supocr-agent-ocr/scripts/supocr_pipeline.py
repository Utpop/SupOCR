#!/usr/bin/env python3
"""Drives SupOCR through its MCP server, one step per call.

The task document on disk is the whole state, so a fresh server per step picks up exactly
where the last one stopped. That is what lets an agent interleave its own vision reads
between steps: nothing has to stay resident, and no page is leased twice.

Every step prints one JSON object on stdout and exits non-zero on a real failure.

  supocr_pipeline.py start   --file FILE --task-id ID [--mode agent|document|compact]
  supocr_pipeline.py next    --task-id ID [--count N] --out DIR
  supocr_pipeline.py submit  --task-id ID --payload FILE
  supocr_pipeline.py status  --task-id ID
  supocr_pipeline.py rows    --task-id ID [--out FILE]
  supocr_pipeline.py fix     --task-id ID --payload FILE
  supocr_pipeline.py export  --task-id ID --out FILE
  supocr_pipeline.py verify  --task-id ID --out FILE

Environment:
  SUPOCR_REPO  repository root, default two levels above this script
  SUPOCR_DATA  task store root, default <repo>/.ocr-live
"""
import argparse
import base64
import json
import os
import subprocess
import sys

def _find_repo():
    """Locates the checkout without a hardcoded path.

    The same file lives in two places: inside the repo at skills/<name>/scripts, and
    installed under the host's skills directory. Walking up from the script finds the
    repo in the first case; the second falls back to the default checkout location. An
    explicit SUPOCR_REPO always wins, so a clone anywhere works.
    """
    explicit = os.environ.get("SUPOCR_REPO")
    if explicit:
        return explicit

    here = os.path.dirname(os.path.abspath(__file__))
    probe = here
    for _ in range(6):
        if os.path.isdir(os.path.join(probe, "src", "SupOCR.Mcp")):
            return probe
        parent = os.path.dirname(probe)
        if parent == probe:
            break
        probe = parent

    return os.path.join(os.path.expanduser("~"), "Documents", "SUPTOSRT")


REPO = _find_repo()
DATA = os.environ.get("SUPOCR_DATA", os.path.join(REPO, ".ocr-live"))


class Session:
    """One MCP server process, alive for exactly one step."""

    def __init__(self):
        os.makedirs(DATA, exist_ok=True)
        env = dict(os.environ)
        env["SUPOCR_DATA"] = DATA
        env["PYTHONIOENCODING"] = "utf-8"
        self.proc = subprocess.Popen(
            ["dotnet", "run", "--project", os.path.join(REPO, "src", "SupOCR.Mcp"), "--no-build"],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            cwd=REPO, env=env, text=True, encoding="utf-8", bufsize=1)
        self.id = 0
        self.call("initialize", {})
        self.proc.stdin.write(json.dumps(
            {"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
        self.proc.stdin.flush()

    def call(self, method, params=None):
        self.id += 1
        frame = {"jsonrpc": "2.0", "id": self.id, "method": method}
        if params is not None:
            frame["params"] = params
        self.proc.stdin.write(json.dumps(frame) + "\n")
        self.proc.stdin.flush()
        line = self.proc.stdout.readline()
        if not line:
            raise SystemExit("MCP server died: " + self.proc.stderr.read()[-3000:])
        return json.loads(line)

    def blocks(self, name, args):
        r = self.call("tools/call", {"name": name, "arguments": args})
        if "error" in r:
            return None, r["error"]
        return r["result"]["content"], None

    def tool(self, name, args):
        content, err = self.blocks(name, args)
        if err is not None:
            return {"__error__": err}
        return json.loads(content[0]["text"]) if content[0]["type"] == "text" else content

    def close(self):
        try:
            self.proc.stdin.close()
        except Exception:
            pass
        self.proc.wait(timeout=60)


def emit(value, code=0):
    print(json.dumps(value, ensure_ascii=False))
    sys.exit(code)


def cmd_start(a):
    s = Session()
    try:
        r = s.tool("supocr_create_task", {"path": a.file, "taskId": a.task_id,
                                          "pageMode": a.mode, "allowOverwrite": True})
    finally:
        s.close()
    emit(r, 0 if "taskId" in r else 1)


def cmd_next(a):
    os.makedirs(a.out, exist_ok=True)
    s = Session()
    pages = []
    try:
        for _ in range(a.count):
            content, err = s.blocks("supocr_get_page", {"taskId": a.task_id})
            if err is not None:
                pages.append({"error": err})
                break
            meta = json.loads(content[0]["text"])
            image = next(c for c in content if c["type"] == "image")
            path = os.path.join(a.out, "p%03d.png" % meta["pageNumber"])
            with open(path, "wb") as f:
                f.write(base64.b64decode(image["data"]))
            # The token identifies the composition these labels came from. Passing it back on
            # submit is what stops a reading taken from one page set being stored against
            # another: three runs over three films share nothing but a page numbering scheme,
            # and page 28 of one is not page 28 of the next.
            pages.append({"page": meta["pageNumber"], "path": path,
                          "width": meta["width"], "height": meta["height"],
                          "labels": meta["labels"],
                          "compositionToken": meta.get("compositionToken", "")})
    finally:
        s.close()
    emit(pages)


def cmd_submit(a):
    payload = json.load(open(a.payload, encoding="utf-8"))
    s = Session()
    out = []
    try:
        for item in payload:
            args = {"taskId": a.task_id, "pageNumber": item["page"], "results": item["rows"]}
            token = item.get("compositionToken")
            if token:
                args["compositionToken"] = token
            out.append({"page": item["page"], "result": s.tool("supocr_submit_ocr", args)})
    finally:
        s.close()
    emit(out)


def cmd_status(a):
    s = Session()
    try:
        r = s.tool("supocr_get_status", {"taskId": a.task_id})
    finally:
        s.close()
    emit(r, 0 if "taskId" in r else 1)


def cmd_rows(a):
    s = Session()
    rows, offset = [], 0
    try:
        while True:
            b = s.tool("supocr_get_review_items",
                       {"taskId": a.task_id, "offset": offset, "limit": 500})
            items = b.get("items", [])
            if not items:
                break
            rows.extend(items)
            offset += len(items)
            if offset >= b.get("total", 0):
                break
    finally:
        s.close()

    if a.out:
        # Tab separated so a shell tool can read it back without a JSON parser.
        # Columns: index, eventId, regionIndex, cropPath, ocrText.
        #
        # The crop path is per region, so the second block of a two-block subtitle can be
        # checked against its own picture. With one crop per event the reviewer was shown the
        # top block and had to accept the dialogue on faith.
        with open(a.out, "w", encoding="utf-8") as f:
            for i, r in enumerate(rows):
                f.write("%d\t%s\t%d\t%s\t%s\n" % (
                    i, r["eventId"], r["regionIndex"], r.get("cropPath") or "", r["ocrText"]))
    emit({"rows": len(rows), "out": a.out or None})


def cmd_fix(a):
    payload = json.load(open(a.payload, encoding="utf-8"))
    s = Session()
    out = []
    try:
        for item in payload:
            out.append({"eventId": item["eventId"], "regionIndex": item.get("regionIndex", 0),
                        "result": s.tool("supocr_update_subtitle",
                                         {"taskId": a.task_id, "eventId": item["eventId"],
                                          "regionIndex": item.get("regionIndex", 0),
                                          "decision": "edit", "text": item["text"]})})
    finally:
        s.close()
    emit(out)


def cmd_export(a):
    s = Session()
    try:
        r = s.tool("supocr_export_srt", {"taskId": a.task_id, "outputPath": a.out,
                                         "allowUnconfirmed": True, "allowOverwrite": True})
    finally:
        s.close()
    emit(r, 0 if "srt" in r else 1)


def cmd_verify(a):
    """Walk every row, then export, then check the artifact. Exits 1 on any failure."""
    s = Session()
    fails = []
    try:
        st = s.tool("supocr_get_status", {"taskId": a.task_id})
        if "taskId" not in st:
            emit(st, 1)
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

        # An event with neither a page slot nor an alias has no picture at all, so nothing can
        # ever read it -- yet the export still writes its row. Ending a run without naming
        # those events is how a subtitle ships with lines nobody looked at.
        if st.get("eventsWithoutRegions"):
            fails.append("events with no picture to read: %s" % st["eventsWithoutRegions"][:5])

        seen, blank, no_time, offset, total = 0, [], [], 0, 0
        while True:
            b = s.tool("supocr_get_review_items",
                       {"taskId": a.task_id, "offset": offset, "limit": 500})
            items = b.get("items", [])
            if not items:
                break
            total = b.get("total", 0)
            for it in items:
                seen += 1
                if not (it.get("ocrText") or "").strip():
                    blank.append(it["eventId"])
                # start/end are seconds in the review payload, not raw PTS.
                if it.get("start") is None or it.get("end") is None:
                    no_time.append(it["eventId"])
            offset += len(items)
            if offset >= total:
                break

        if blank:
            fails.append("blank rows: %d (%s)" % (len(blank), blank[:3]))
        if no_time:
            fails.append("rows without timestamps: %d" % len(no_time))
        if seen != total:
            fails.append("walked %d of %d rows" % (seen, total))

        exp = s.tool("supocr_export_srt", {"taskId": a.task_id, "outputPath": a.out,
                                           "allowUnconfirmed": True, "allowOverwrite": True})
        if "__error__" in exp:
            fails.append("export failed: %s" % exp["__error__"])
        elif exp.get("skippedNoText"):
            fails.append("export skipped %d rows without text" % exp["skippedNoText"])
    finally:
        s.close()

    summary = {"taskId": a.task_id, "pages": st.get("pages"), "rows": seen,
               "cues": exp.get("cues") if "__error__" not in exp else None,
               "srt": a.out, "problems": fails}
    emit(summary, 1 if fails else 0)


def main():
    p = argparse.ArgumentParser(description="SupOCR MCP pipeline, one step per call.")
    sub = p.add_subparsers(dest="cmd", required=True)

    def add(name, fn, **kw):
        sp = sub.add_parser(name)
        for k, v in kw.items():
            sp.add_argument("--" + k.replace("_", "-"), dest=k, **v)
        sp.set_defaults(fn=fn)

    add("start", cmd_start,
        file=dict(required=True), task_id=dict(required=True),
        mode=dict(default="agent"))
    add("next", cmd_next,
        task_id=dict(required=True), count=dict(type=int, default=1),
        out=dict(required=True))
    add("submit", cmd_submit, task_id=dict(required=True), payload=dict(required=True))
    add("status", cmd_status, task_id=dict(required=True))
    add("rows", cmd_rows, task_id=dict(required=True), out=dict(default=None))
    add("fix", cmd_fix, task_id=dict(required=True), payload=dict(required=True))
    add("export", cmd_export, task_id=dict(required=True), out=dict(required=True))
    add("verify", cmd_verify, task_id=dict(required=True), out=dict(required=True))

    a = p.parse_args()
    a.fn(a)


if __name__ == "__main__":
    main()
