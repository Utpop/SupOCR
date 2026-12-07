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
```

## Build and test

```bash
dotnet build SupOCR.slnx
dotnet run --project tests/SupOCR.Pgs.Tests        # 47 tests, in process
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
