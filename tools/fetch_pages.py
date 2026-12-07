import sys, os, json, base64
sys.path.insert(0, os.path.abspath("skills/supocr-agent-ocr/scripts"))
import supocr_pipeline as sp

task, out = sys.argv[1], sys.argv[2]
start, end = int(sys.argv[3]), int(sys.argv[4])
os.makedirs(out, exist_ok=True)
s = sp.Session()
rows = []
try:
    for n in range(start, end + 1):
        content, err = s.blocks("supocr_get_page", {"taskId": task, "pageNumber": n})
        if err is not None:
            rows.append({"page": n, "error": err})
            continue
        meta = json.loads(content[0]["text"])
        img = next(c for c in content if c["type"] == "image")
        path = os.path.join(out, "q%03d.png" % n)
        with open(path, "wb") as f:
            f.write(base64.b64decode(img["data"]))
        rows.append({"page": n, "path": path, "labels": meta["labels"]})
finally:
    s.close()
print(json.dumps(rows, ensure_ascii=False))
