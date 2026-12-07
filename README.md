# SupOCR

Windows tool that converts SUP/PGS image subtitles into SRT text, using a vision model for
the actual reading.

## Status

| Capability | State |
|---|---|
| SUP / PGS parsing, RLE, palette, timeline | working, verified on 9 real files |
| Region extraction (multi-block events) | working |
| Fade / cross-fade merging | working (1037 frames collapsed on one sample) |
| Page composition (12 slots, label column) | working |
| stdio MCP server with page images | working, verified end to end |
| Review model (OCR / suggestion / manual kept apart) | working, 47 unit tests |
| WinUI 3 desktop app with three panes | working, launches and loads a task |
| SRT export from confirmed text | working |
| Direct API OCR / proofreading | not implemented |
| Adaptation of page size on label loss | designed, not implemented |

## Quick start

```bash
dotnet build SupOCR.slnx

# inspect one file
dotnet run --project src/SupOCR.Cli -- "SUPaa/海上花 (1998).sup"

# compose OCR pages plus manifest
dotnet run --project src/SupOCR.Cli -- "SUPaa/海上花 (1998).sup" --pages out/pages

# desktop app
dotnet build src/SupOCR.App -p:WindowsAppSDKSelfContained=true \
  -p:SelfContained=true -p:RuntimeIdentifier=win-x64
./src/SupOCR.App/bin/Debug/net10.0-windows10.0.26100.0/win-x64/SupOCR.App.exe
```

## MCP server

```bash
dotnet run --project src/SupOCR.Mcp -- --storage ./data/tasks
```

| Tool | Purpose |
|---|---|
| `supocr_inspect_sup` | parse a file and report statistics |
| `supocr_create_task` | parse, split regions, merge fades, compose pages |
| `supocr_list_tasks` | tasks with progress |
| `supocr_get_page` | one page as an MCP `image` block plus its label table |
| `supocr_submit_ocr` | store text per label; unknown labels rejected |
| `supocr_get_review_items` | joined OCR / suggestion / decision rows |
| `supocr_submit_proofreading` | store an AI proposal without touching OCR text |
| `supocr_update_subtitle` | accept / reject / edit / reset one event |
| `supocr_get_status` | pages, OCR coverage, review counts |
| `supocr_export_srt` | write SRT, or preview it |

`get_page` returns the composed page as an MCP `image` content block together with a
`labels` map from `#NNN` to `EventId`. The agent reads the picture and answers one line
per label; `submit_ocr` resolves each label to an event and rejects unknown ones.

## Desktop app

Three panes: event list with status colour, the original subtitle image with a zoomable
scroll viewer, and the review panel showing OCR text, AI suggestion with its reason, and
the final text box. Filters cover pending, suggested, uncertain, failed and confirmed.
Keyboard: `Ctrl+O` open, `Ctrl+E` export, `Enter` accept, `Del` reject,
`Ctrl+Up`/`Ctrl+Down` move through the list.

## Design decisions

**Pages, not one image per cue.** 12 slots per 1920x1280 page at 60 px glyph height.
One tool call and one metadata block per 12 cues instead of per cue.

**A printed label column.** The model echoes `#NNN`. Mapping becomes a lookup instead of
an inference about row order.

**Fade merging by similarity.** A fade-in emits one display set per step whose palette
changes with each step. Exact hashes fail because anti-aliased edges drift; the signature
compares 6 px block grids by Jaccard overlap at 0.82, then absorbs sub-0.3 s transients.

**One core, two front ends.** `SupOCR.Application` holds every decision. The MCP server
maps JSON-RPC onto it; the XAML app binds to it. Neither reimplements rules.

## Known limitations

- `dotnet test` does not run on this host; use `dotnet run --project tests/SupOCR.Pgs.Tests`.
- Only the repository tree is writable from .NET here, so tasks default to `./data`.
- Page size is fixed by the layout key.
- Export warns about unconfirmed rows but does not refuse them.
- Real vision-model accuracy on a 12-slot page has not been measured yet.
