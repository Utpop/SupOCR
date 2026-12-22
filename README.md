# SupOCR

**Convert Blu-ray SUP/PGS image subtitles into editable, reviewable SRT text on Windows — using vision models instead of a bundled OCR engine.**

SupOCR is a .NET 10 desktop application and stdio MCP server for subtitle work. It decodes PGS image subtitles, isolates each text block, collapses fade and cross-fade frames into single cues, lays regions out on labelled PNG pages, and maps vision-model transcriptions back to events by printed label. OCR text, AI proofreading proposals and human decisions stay separate, and exported timestamps always come from the parser.

## What it does

- **SUP/PGS decoding** — parses Blu-ray presentation graphics: RLE objects, BT.601 palettes, palette updates, window-relative cropping, 32-bit PTS unwrapping and spliced-stream warnings.
- **Faithful cue structure** — splits multi-block compositions into regions, merges fading frames by block-shape similarity, absorbs short transients and shares slots between identical bitmaps.
- **Labelled OCR pages** — three presets: `agent` (12 slots, 1920×1280), `compact` (8 slots, 1920×1280) and `document` (40 slots, 1920×3280).
- **Agent-driven OCR** — the stdio MCP server returns composed pages as images; the agent transcribes by printed label and carries a composition token so a reading can never land on a replaced page set.
- **Optional Direct API** — DeepSeek document OCR mapped by returned boxes, OpenAI-compatible chat vision mapped by echoed labels, and text-only batched proofreading that only proposes edits.
- **Human-in-the-loop WinUI 3 app** — three-pane review with source crop, OCR text, AI suggestion and final text; decisions are recorded per region.
- **Safe export** — writes SRT from original timestamps, clips overlaps, floors zero-length cues at 1 ms and can refuse unreviewed rows with strict mode.
- **Operational safeguards** — cross-process task locking, atomic writes, overwrite guards, blank-reply rejection, damaged-task reporting and Windows DPAPI-protected API keys for desktop settings.

## Pipeline

```text
.sup → PGS decode → region extraction → fade merge → labelled page composition
     → agent vision or Direct API → label/box mapping → review (OCR | proposal | human)
     → SRT export with original timestamps
```

The desktop app and MCP server share one core (`SupOCR.Application`); neither reimplements task, review or export rules. The repository also ships a model-invocable agent skill at `skills/supocr-agent-ocr/` for the full OCR → proofread → SRT workflow.

## Requirements

- Windows with the .NET 10 SDK.
- For the desktop app: the self-contained Windows App SDK build below.
- A vision/chat model for OCR: either an agent host that can read MCP image results, or your own DeepSeek / OpenAI-compatible credentials. No API keys or local OCR engine are included.

## Quick start

```bash
dotnet build SupOCR.slnx
dotnet run --project tests/SupOCR.Pgs.Tests

# Inspect a subtitle file, or compose OCR pages
dotnet run --project src/SupOCR.Cli -- "film.sup"
dotnet run --project src/SupOCR.Cli -- "film.sup" --pages out/pages --mode agent

# stdio MCP server (<data-root> holds tasks/ and settings.json)
dotnet run --project src/SupOCR.Mcp -- --storage <data-root>

# Desktop app
dotnet build src/SupOCR.App -p:WindowsAppSDKSelfContained=true -p:SelfContained=true -p:RuntimeIdentifier=win-x64
```

Task data defaults to a writable data root, probing `SUPOCR_DATA`, `./data`, the executable directory, LocalAppData, the user profile and temp; `--storage` overrides it. Desktop settings and DPAPI-protected keys live in `<dataRoot>/settings.json`.

## Status and limits

- SUP decoding, fade merging, page composition, MCP workflow, review model, desktop app and SRT export are implemented and covered by the unit suite plus scripted end-to-end checks.
- The Direct API engines are implemented and verified against a geometry-accurate mock; no live endpoint run is recorded yet.
- Real vision-model accuracy depends on the reader used and is not an automated regression; the non-redistributable film corpus is not shipped.
- Export includes unreviewed OCR by default; reviewed-only output is opt-in via strict mode. Unsupported: local OCR engines and automatic page-preset downgrade.

For architecture, every MCP tool, exact commands, storage layout, format gotchas and verification gaps, see `AGENTS.md`.
