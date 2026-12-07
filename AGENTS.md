# AGENTS.md

SupOCR converts SUP/PGS image subtitles into SRT text subtitles on Windows.

## What this repository is

A .NET 10 solution with a WinUI 3 desktop app, a stdio MCP server for agent-driven work,
and a shared core. Both front ends call the same services; neither reimplements logic.

## Hard constraints

- OCR is performed by the agent's vision model. Do not add a local OCR engine
  (Tesseract, PaddleOCR, RapidOCR, Windows OCR, onnx) as a runtime dependency.
- The agent maps results by label, never by row order. An unknown label is rejected and
  reported, never guessed.
- Timestamps belong to the parser. No model output may alter start or end times.
- A suggestion never overwrites OCR text or a human decision. Three texts stay separate:
  `OcrText`, `ProposedText`, `FinalText`.
- Only a human decision writes `FinalText`. `ManualRecord` is the only source of
  confirmed text in an export.

## Layout

```
src/SupOCR.Domain        events, regions, shape signature, merge rules, review model
src/SupOCR.Pgs           SUP container, PGS segments, RLE, palette, timeline
src/SupOCR.Rendering     compositor, region split, page composer, PNG writer
src/SupOCR.Subtitles     SRT writer and export validation
src/SupOCR.Application   TaskService, TaskStore, StorageLocator: the shared core
src/SupOCR.Mcp           stdio MCP server (transport only)
src/SupOCR.App           WinUI 3 desktop app
src/SupOCR.Cli           inspection and page-generation tool
tests/SupOCR.Pgs.Tests   unit tests (xUnit v3)
skills/supocr-agent-ocr  agent-driven OCR -> proofread -> SRT pipeline (host skill)
tools/                   e2e drivers, probes, the verify and mutation harnesses
```

## Build and test

```bash
dotnet build SupOCR.slnx
dotnet run --project tests/SupOCR.Pgs.Tests        # 239 tests, in process
dotnet run --project src/SupOCR.Cli -- "file.sup" --pages out/pages
dotnet run --project src/SupOCR.Mcp                # stdio MCP server
```

The WinUI app needs a runtime identifier and self-contained output on this host:

```bash
dotnet build src/SupOCR.App -p:WindowsAppSDKSelfContained=true \
  -p:SelfContained=true -p:RuntimeIdentifier=win-x64
```

`dotnet test` does not run here: the test host cannot open a handle on its parent
process (Win32 error 5). Use `dotnet run` on the test project.

## The agent pipeline

`skills/supocr-agent-ocr` drives one whole film through MCP: create the task, read composed
page images with the agent's vision, submit by label, proofread against the source crops,
export and verify. It is a host skill, so it runs when the user says **supocr** and a film
name, not from a loose request.

```bash
S=skills/supocr-agent-ocr/scripts
bash $S/supocr_start.sh "成功的滋味"                       # -> taskId, pages
python $S/supocr_pipeline.py next --task-id ID --count 12 --out tools/ocr-pages
python $S/supocr_pipeline.py submit --task-id ID --payload batch.json
python $S/supocr_pipeline.py verify --task-id ID --out out.srt   # exits 1 until complete
```

Each step is one process and one MCP server; state is the task document on disk, so steps
interleave with vision reads and nothing stays resident. `verify` is the completion gate:
every page submitted, every row carrying text and a timestamp, the exported SRT then checked
independently. Report its `problems` array rather than asserting the run is done.

Proofreading corrects only what the source crop contradicts. A reading that looks wrong but
matches the crop is the film's own text; changing it is rewriting the subtitle.

## Data location

`StorageLocator` probes candidates in order and uses the first writable one:
`--storage` / `SUPOCR_DATA` / `./data` / `<exe>/data` / LocalAppData / home / temp.
On this host only the repository tree is writable from .NET, so tasks land in `./data`.

## Sampling

`SUPaa/` holds nine real SUP files used as the regression corpus. Any timeline or
decoding change must be re-measured against all of them.

## Things that bite

- A size-0 SUP segment is legal (the End segment). Filtering empty payloads drops every
  display set and the whole file parses to zero events.
- Studio-range luma (16-235) must be expanded, or white text composites as grey.
- One subtitle event can hold several visual blocks (a top note plus a bottom line).
  Regions are split before OCR; treating the event as one rectangle glues them together.
- PGS fade-ins emit one display set per step. Without merging, cues last ~40 ms. Exact
  mask hashes do not fix it; the ink mask drifts a pixel per frame, so matching uses
  block-level Jaccard similarity.
- `StreamReader` must live for the whole stdio session; rebuilding it per frame discards
  buffered input.
- WinUI lays out in logical pixels while `AppWindow.Size` is physical. Sizing the window
  without multiplying by `RasterizationScale` squeezes the panes on a scaled display.
- `App.Log` must write somewhere writable, or a crash looks like a silent exit.
