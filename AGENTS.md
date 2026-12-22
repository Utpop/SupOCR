# AGENTS.md

SupOCR converts SUP/PGS image subtitles to SRT on Windows: .NET 10 solution with a WinUI 3 desktop app, a stdio MCP server and one shared core. OCR runs on agent vision or the optional Direct API engines; never add a local OCR engine (Tesseract, PaddleOCR, RapidOCR, Windows OCR, onnx) as a runtime dependency.

## Invariants

- **Labels, never row order.** `supocr_get_page` returns a composed PNG plus `labels` mapping each printed `#NNN` to an `EventId`; submit resolves labels against that page's slots. Unknown labels and blank/whitespace text are rejected and listed in `rejectedLabels`; partial submissions are allowed. A page becomes `Submitted` only if at least one slot on it holds non-blank OCR, else it returns to `Pending` without a lease.
- **Timestamps belong to the parser.** PGS PTS is 32-bit 90 kHz, unwrapped to 64-bit; no model output may alter start/end. Only export normalises geometry: sort by start then `SourceOrder`, clip an overlapping end to the next start, raise zero/negative duration to 1 ms. SRT is UTF-8 without BOM, sequentially numbered, skips empty cues and normalises newlines. `SrtWriter.Validate` is only a lint; `tools/validate_srt.py` independently checks the written file.
- **Three texts stay separate:** `OcrText`, `ProposedText`, `FinalText`. Only human decisions write `ManualRecord`/`FinalText`: `ApplyReviewDecision` accepts (proposal if present, else OCR), rejects (OCR), edits (supplied text) or resets (removes the decision); bulk `AcceptSuggestions` accepts only rows with proposals. Proofreading and agent proposals never overwrite OCR or a decision. Alias fill may overwrite OCR when its source disagrees (unless a human decision exists) but never `ManualRecord`. `EffectiveText` is non-empty `FinalText` when origin is `Manual`, else `OcrText`; `ManualRecord` is the only confirmed source. Export defaults to `allowUnconfirmed=true` (includes OCR); `false` refuses any row with text lacking a human decision.
- **One event, several regions.** `OcrRecord.Key(eventId, regionIndex)` is plain `eventId` for region 0 and `eventId^N` above. OCR, suggestions, decisions, aliases, proofreading and coverage all key by region; review has one row per region; preview and export share `BuildFinalLines`, joining regions top-first into one cue. Crops are `regions/<eventId>.png` (region 0) and `regions/<eventId>^N.png`. Identical bitmaps share a slot; extra events become aliases targeting `label|page|event|region` (a legacy 3-part target resolves as region 0). Aliases are not orphans: `eventsWithoutRegions` reports only events with neither slot nor alias.

## Layout

```
src/SupOCR.Domain        events, regions, ShapeSignature, EventMerger, review model; no I/O or images
src/SupOCR.Pgs           SUP container, segments, RLE, palettes, PTS unwrapping, timeline
src/SupOCR.Rendering     compositor, RegionExtractor, PageComposer/PageLayoutPresets, ShapeHasher, PNG
src/SupOCR.Subtitles     SrtWriter and its validation lint; never calls a model
src/SupOCR.Ocr           Direct API engines, prompts, DeepSeekBoxMapper; no task state
src/SupOCR.Application   TaskService/TaskStore/TaskDocument/StorageLocator/ApiSettings, OcrRunner, ProofreadRunner: shared core
src/SupOCR.Mcp           stdio JSON-RPC transport, tool schemas, argument validation; no business rules
src/SupOCR.App           WinUI 3 desktop app: windows, bindings, keyboard flow; no business rules
src/SupOCR.Cli           inspection, diagnostics, page and region-crop generation
tests/SupOCR.Pgs.Tests   xUnit v3 in-process tests
skills/supocr-agent-ocr  model-invocable agent OCR -> proofread -> SRT pipeline (host skill)
tools/                   e2e drivers, probes, mock API, verify/mutation harnesses, IconGen
```

Both front ends call `SupOCR.Application`; neither reimplements task, review or export rules. `Domain` touches no IO/images; `Pgs` knows nothing about OCR; `Rendering` never changes timestamps; `Subtitles` never calls a model; `Mcp` and `App` hold no business logic; `Ocr` engines hold no task state.

## Build, test, run

```bash
dotnet build SupOCR.slnx
dotnet run --project tests/SupOCR.Pgs.Tests          # xUnit v3 in-process; currently 250 pass, 0 fail, 0 skip
dotnet run --project src/SupOCR.Cli -- "file.sup"    # inspect only
dotnet run --project src/SupOCR.Cli -- "file.sup" --pages out/pages --mode document
dotnet run --project src/SupOCR.Mcp -- --storage <data-root>   # stdio MCP server
dotnet build src/SupOCR.App -p:WindowsAppSDKSelfContained=true -p:SelfContained=true -p:RuntimeIdentifier=win-x64
```

`dotnet test` does not work for this project (vstest/testhost fails); use `dotnet run` on the test project. The WinUI build needs a runtime identifier and self-contained Windows App SDK; the debug exe lands in `src/SupOCR.App/bin/Debug/net10.0-windows10.0.26100.0/win-x64/`.
CLI exit codes: 0 subtitles read, 1 read but zero events, 2 bad usage/missing file/unwritable pages dir/unknown mode when composing. Options: `--pages`, `--mode agent|document|compact`, `--max`, `--diag`, `--mismatch`, `--list`, `--list-short`, `--at <pts> [--at-out]`, `--region-images`, `--region-crops`.

## MCP server

Newline-delimited JSON-RPC 2.0 over stdin/stdout; only JSON-RPC on stdout, logs on stderr. Blank lines and notifications get no reply; malformed JSON or a frame containing U+FFFD replacement characters -> `-32700`; non-object/batch array -> `-32600` (batches unsupported); unknown method/tool -> `-32601`; errors do not end the session; 2 MB frames work. Keep one `StreamReader` for the session (rebuilding per frame loses buffered input). Arguments are type-strict (`"1"` is not an integer, `40` is not a string, whole-number doubles like `1.0` are integers); missing required arguments are named.

| Tool | Purpose |
|---|---|
| `supocr_inspect_sup` | parse `path` + optional `maxEvents`, report stats; creates nothing |
| `supocr_create_task` | parse/split/merge/compose; `pageMode` `agent` default, `compact`, `document`; refuses existing task unless `allowOverwrite`; `.sup` only |
| `supocr_list_tasks` | openable tasks with progress |
| `supocr_list_damaged_tasks` | unreadable task dirs with directory/reason/hint; separate so one bad document never hides healthy tasks |
| `supocr_rebuild_pages` | recompose for `pageMode` (default `document`); pages return to `Pending`, OCR rows kept with page/label cleared |
| `supocr_get_page` | text metadata + PNG `image` block; omitting `pageNumber` leases the next pending page (`leaseSeconds` default 600); expired leases are reclaimable |
| `supocr_submit_ocr` | store `results: [{label,text,uncertain?}]` for one page; optional `engineName` default `dsh-agent`, `modelName`, `compositionToken` |
| `supocr_get_review_items` | joined OCR/proposal/final rows; `filter` `all|pending|suggested|uncertain|failed|confirmed`, `offset` 0, `limit` 50 |
| `supocr_submit_proofreading` | one proposal per `eventId`+`regionIndex`; never overwrites OCR or a decision; `evidenceType` default `VisualReview` |
| `supocr_update_subtitle` | human decision `accept|reject|edit|reset` per event+region; `edit` needs `text` |
| `supocr_get_status` | pages, pending/submitted, OCR/suggestion/manual counts, completion, `eventsWithoutRegions`, `pagesMissingImages`, `lowCoveragePages` |
| `supocr_run_direct_api` | Direct OCR over pending pages: `provider` `openai` default or `deepseek`, `endpoint`, `model`, `apiKey`, `limitPages`, `concurrency` |
| `supocr_run_direct_proofreading` | text-only proposals: required `endpoint`,`model`; `apiKey`, `batchSize` 60, `maxEvents` 5000 |
| `supocr_export_srt` | write SRT or `preview=true`; `outputPath` defaults to source `.srt`; `allowUnconfirmed` true, `allowOverwrite` false by default |
| `supocr_delete_task` | remove task dir, pages and crops |

`get_page` metadata: `taskId, pageNumber, totalPages, width, height, labels, compositionToken, format`, then the PNG. `compositionToken` is 16 hex chars per composition; pass it back on submit or a mismatch is refused because labels described a replaced page set (omitting it still works for old tasks). `submit_ocr` returns `accepted, rejectedLabels, aliasFilled, remainingPages, compositionToken, suspectRows`. `suspectRows` are stored, not rejected, when submitted text has more lines than the slot's recorded `InkBands` (zero = old geometry, no judgement); check them against the crop. Task id defaults to the first 12 lowercase hex chars of SHA-256 over the full source path.

- **Re-import/rebuild:** replacing an existing task is refused unless `allowOverwrite`, naming rows/decisions at risk. `rebuild_pages` uses overwrite internally with a unique snapshot restored if composition throws, removes the backup on failure, and fails before touching data if the source is gone. **Current code caveat:** rebuild restores every OCR row by its `EventId`, but `Suggestions` and `Manual` are filtered by `live.Contains(key)` where `live` holds plain event ids, so entries keyed `eventId^N` (region > 0) are dropped; only region-0 proposals/decisions survive. Verify before relying on rebuild to keep per-block decisions.
- **Export/page state:** export refuses to overwrite a non-empty file only when `outputPath` is explicit and `allowOverwrite` is false (a zero-byte file is allowed; omitting `outputPath` skips that guard). A missing page image throws with path and repair (`supocr_rebuild_pages`); status lists affected pages. `lowCoveragePages` = some text but under 80% of slots filled; wholly unread pages are not low coverage. Orphans have no picture and pipeline `verify` fails while any exist.
- **Store:** `TaskStore.Update` holds an in-process monitor plus exclusive `.update.lock` (`FileShare.None`, 10 ms retries for ~6 s), loads under the lock, then saves via unique temp file and retrying `File.Move(overwrite:true)`. Invalid/empty/missing documents do not throw out of `TryLoad`; `list_damaged_tasks` reports them and `get_status` separates "not found" from "exists but cannot be read".

## Pages and layout

| `pageMode` | Slots | Canvas | Intended reader |
|---|---|---|---|
| `compact` | 8 | 1920x1280 | chat model that loses labels at 12 |
| `agent` (default) | 12 | 1920x1280 | agent/chat vision echoing printed labels |
| `document` | 40 | 1920x3280 | DeepSeek document OCR billing per page |

Presets share glyph target 60 px, label column 120 px, label glyph 28 px, label gap 16 px, text origin x=136, background `#1A1A1A`, scale clamp 0.3..2.5. `LayoutVersion` 2 for agent/compact, 3 for document; every setting/version feeds `CacheKey()`, so changes invalidate cached geometry/page hash. Slot count is baked into PNGs, fixed at creation, changed only by rebuild (no automatic downshift; choose compact deliberately). `PageLayoutPresets.ForSlots`: >=24 document, <=8 compact, else agent.
`PageComposer` shrinks oversized regions to usable width (never drops), gives a region taller than the canvas its own page, lays slots deterministically, and shares one slot among identical bitmaps. Slots record `TopPx`, `BottomPx`, `InkBands`; the label is centred in the first glyph line and clamped so one-line/two-line slots align and label never overlaps text. Review crops keep the source's internal line offsets (no reflow). Update `PageLayoutTests`, `LabelPlacementTests`, page-geometry tests with layout/label changes.

## Direct API

- **DeepSeek document OCR** (default endpoint `https://api.deepseek.com/v1/tools/ocr`, no model): `multipart/form-data` with `purpose` (default `rich_layout_recognition`; MCP `model` overrides it) and `file` PNG. Parses `<|ref|>text<|/ref|><|box|>[[x1,y1,x2,y2]]<|/box|>` (also plain `</ref>`/`</box>`). Box coords are 0..1000; vertical centre scales by page height and maps to the slot whose `[TopPx,BottomPx]` contains it. A ref without box, empty text or a box outside every slot is dropped and never shifts later lines; inverted y pairs normalise. Without usable markers, order fallback works only if non-empty line count equals ordered slot/label count exactly. `finish_reason=length` marks truncation; HTTP 400/402/413 fail immediately, others retry (default 2, exponential backoff; timeout 180 s).
- **OpenAI-compatible vision** (`provider=openai`, engine `direct-api`) needs `endpoint` and `model`; posts a data-URL PNG to chat completions (`temperature=0`, `max_tokens=4096`). Prompt wants one `<label>|<text>` line per slot, literal `\n` for breaks, `NONE` if nothing legible; parser keeps only known labels and ignores prose/unknown labels. No count-based refusal here, so missing labels stay unfilled and can surface as low coverage. Preferred slots/page: 12 here, 40 for DeepSeek; `run_direct_api` returns `layoutWarning` when the task's average slots differ from the engine preference by >50%.
- Missing `apiKey` returns `-32003` before any request; `openai` without endpoint/model and proofreading without endpoint/model fail the same way. Direct proofreading is text-only over stored OCR rows: batch 60, `MaxEvents` 5000, only undecided rows without a proposal, stops after 2 consecutive failed batches, stores each successful batch immediately as proposals (never final text). `OcrRunner` defaults `Concurrency=2`, `MaxPages=500`, `LimitPages` caps budget, `AbortBelowLineCoverage=0.2` stops after a page returns under 20% of slots. Leases are taken sequentially a window at a time and network reads overlap; a failed page returns to `Pending` and is marked attempted for that run; cancellation releases only the cancelled page and does not mark it attempted. The composition token travels with every direct submit.
- Both channels have mock verification only; no live endpoint run is recorded (mock: `python -u tools/mock_deepseek.py 8811`; driver: `python -u tools/e2e_direct.py 8811`).
- **Desktop settings:** `<dataRoot>/settings.json` beside `tasks/` (same root as `--storage`/`SUPOCR_DATA`), written via unique temp + move. Groups: document OCR (endpoint, key; default DeepSeek URL), chat vision (endpoint, model, key), proofreading (endpoint, model, key, batch 60). Keys are `dpapi:<base64>` via Windows DPAPI `CryptProtectData` for the current account (`CRYPTPROTECT_UI_FORBIDDEN`); if protection fails they are stored `plain:<text>` and the dialog warns. Unknown prefixes are read as written; missing/corrupt settings use defaults; save failure shows in the status bar and the run continues. MCP tools take credentials as call arguments, not from this file.

## Storage and data location

`StorageLocator` probes for writability (create dir, write/delete `.write-probe`), first success wins: `--storage`, `SUPOCR_DATA`, `<cwd>/data`, `<exeDir>/data`, `%LOCALAPPDATA%/SupOCR/data`, `%USERPROFILE%/SupOCR/data`, temp `SupOCR-data`; none writable throws. Layout: `<dataRoot>/tasks/<taskId>/task.json`, `pages/*.png`, `regions/*.png`; settings at `<dataRoot>/settings.json`. `App.Log` appends to `<cwd>/data/app.log` and swallows write failures, so an unwritable cwd makes crashes look silent.

## Agent OCR pipeline (host skill)

`skills/supocr-agent-ocr/SKILL.md` is the source of truth for the skill and is model-invocable (keep `disable-model-invocation` out of its frontmatter). Copy the whole directory to the host's skills location (`~/.dsh/skills/` here). Both copies resolve the checkout via `SUPOCR_REPO`, else walking up for `src/SupOCR.Mcp`, else `~/Documents/SUPTOSRT`; `supocr_pipeline.py` defaults its data root to `$SUPOCR_DATA` or `<repo>/.ocr-live`. Each step starts one MCP server with `dotnet run --project src/SupOCR.Mcp --no-build` (build first), prints JSON and exits; all state is the task document on disk, so steps interleave with vision reads and nothing stays resident.

```bash
S=skills/supocr-agent-ocr/scripts
bash "$S/supocr_start.sh" "成功的滋味"          # optional trailing --mode agent|document|compact; unique *.sup match -> task JSON
python "$S/supocr_pipeline.py" next --task-id ID --count 12 --out tools/ocr-pages
python "$S/supocr_pipeline.py" submit --task-id ID --payload batch.json
python "$S/supocr_pipeline.py" status --task-id ID
python "$S/supocr_pipeline.py" rows --task-id ID --out rows.tsv
python "$S/supocr_pipeline.py" fix --task-id ID --payload fixes.json
python "$S/supocr_pipeline.py" verify --task-id ID --out out.srt   # exit 1 until clean
```

`supocr_start.sh` finds one `.sup` whose name contains the argument under `${SUPOCR_SUBTITLES:-<repo>/SUPaa}`, derives an ASCII task id or `task-<md5 8>`, then calls `supocr_pipeline.py start --file FILE --task-id ID --mode MODE`; direct `start` requires `--file` and `--task-id` (mode default `agent`). **`start` passes `allowOverwrite: true`, so re-running it on an existing task wipes stored text**; check `status` first unless starting over on purpose.

- `next` saves `pNNN.png` under `--out` and returns `[{page,path,width,height,labels,compositionToken}]`. Read the PNGs yourself, one label per row, never row order; a two-line crop is one cue with `\n`. Preserve source language, full-width punctuation, `……`, `——`, quotes, parentheses, spaces and speaker dashes; never translate, polish or invent. Omit a blank crop's label and report it. A film is 100+ vision calls; read ~8-12 pages per turn. Carry each page's `compositionToken` in its submit item and check every `suspectRows` entry against its crop before declaring done.
- `batch.json`: `[{"page":1,"compositionToken":"...","rows":[{"label":"#001","text":"...","uncertain":"..."}]}]`. `fix` items: `[{"eventId":"...","regionIndex":0,"text":"..."}]`, each an `edit` human decision. `rows.tsv` columns: `index, eventId, regionIndex, cropPath, ocrText` (tab-separated). Proofread against each row's `cropPath`, never a guessed file name: **change only what the source crop contradicts.** If a reading looks wrong but matches the crop, it is the film's own text; changing it is rewriting. Record every correction with the crop checked, plus every doubtful row left unchanged and why.
- `verify` is the completion gate: fails on `pendingPages`, `submittedPages != pages`, `missingText`, `lowCoveragePages`, `pagesMissingImages`, `eventsWithoutRegions`, any review row with blank `ocrText` or null `start`/`end`, or export `skippedNoText`. It exports with `allowUnconfirmed=true` and `allowOverwrite=true`, so every row with text is included and `--out` is overwritten; confirm rows only when a reviewed-only export is wanted. It does NOT run `validate_srt.py`; run that separately for an independent strict check. Report `problems`, pages submitted/total, rows, blanks, cues, corrections, and structural counts (overlaps, zero-length cues, backward jumps, numbering). `verify` exit 0 is the only definition of done.
- `fix` writes human `edit` decisions; OCR, proposal and final text stay separate. A cue can hold two visual blocks (e.g. top note + dialogue): split, read, reviewed and stored per region, then joined top-first on export — not a parser merge bug. CLI `--at <pts>` dumps the composed canvas beside each split region; rebuild regenerates per-region crops. Rebuild returns pages to `Pending` while keeping OCR rows, so they must be read again (see rebuild caveat above).

## Format, timeline and rendering gotchas

- SUP is a flat record stream: `"PG" | PTS u32be | DTS u32be | type u8 | size u16be | payload`; types `0x14` palette, `0x15` object, `0x16` presentation composition, `0x17` window, `0x80` end of display set. **A size-0 segment is legal** (an End segment); filtering empty payloads drops whole display sets. `SupReader` resyncs on lost `PG` magic, handles truncated headers/payloads, and reports a backward PTS jump beyond 90,000 ticks (1 s): first three with offsets, then one summary. `PtsUnwrapper` adds 2^32 on a drop below half the wrap (~13.25 h at 90 kHz) and reports wrap count. A spliced stream can warn yet still yield plausible cues; the stray segment may produce no event.
- `0x80` Epoch Start and `0xC0` Epoch Continue reset palette/object/partial-object/window stores; `0x40` Acquisition and `0x00` Normal continue. PDS entries are `entryId,Y,Cr,Cb,alpha` after palette id/version; colours are BT.601 studio range, so expand luma 16..235 to 0..255 or white text composites grey; never swap Cr/Cb. Palettes are kept by id per epoch and chosen by PCS `paletteId`; the last parsed palette is only fallback when the named id is missing. A `paletteUpdateOnly` composition re-colours what is already displayed and is not a new event. Cropped objects are addressed **inside their window**: origin `window.X + Crop.X`, `window.Y + Crop.Y`; uncropped objects use the window origin. Use the single helper `CompositionObject.OriginX/OriginY`; never duplicate the expression.
- Object RLE (US 7912305 B1) uses literal colour bytes, `00 00` EOL, short/long zero and colour runs. Clip an over-long run to row width instead of aborting (encoders pad final runs); missing trailing EOL keeps decoded rows; short objects keep their rows. Undecodable objects produce warnings (capped/summarised), never silent loss. A subtitle event is a composed screen, not one PGS object: several objects/windows can compose it and one object/bitmap can back many events. An event ends at the next display set that changes the screen; an empty composition is an explicit clear.
- `EventMerger` merges only consecutive events whose region count matches and whose per-region `ShapeSignature` Jaccard similarity is >=0.82 within gap <=45,000 ticks (0.5 s). The signature uses 6 px blocks with alpha >=64 as ink; exact mask hashes fail on fade drift. Events shorter than 27,000 ticks (0.30 s) are transients: a middle one extends the previous cue's end and never starts a new cue; a leading run is accumulated and hands its earliest start to the first real cue only if it follows within 0.5 s (a gap keeps the later start unchanged). A repeated line separated by another event stays separate. Keep corpus short cues at zero.

## Desktop app and UI verification

- Three panes: event list with status colour; source crop fitted to pane; review panel with OCR text, AI suggestion + reason, final text. Toolbar: open SUP (`Ctrl+O`), load task, cancel run, confirm OCR as reviewed (`Ctrl+Enter`), bulk accept proposal rows, accept suggestion (`Enter`), reject suggestion (`Del`), auto OCR (Direct API), AI proofread, rebuild pages, settings, export SRT (`Ctrl+E`); `Ctrl+Up/Down` moves selection without leaving the text box. Buttons enable only when applicable (accept needs a proposal; confirm disabled on a confirmed row). App uses the same `TaskService` as MCP.
- `MainWindow` reloads the task from disk before rebuilding rows after every mutation; `FileSystemWatcher` on `task.json` with 400 ms debounce reloads external writes, keeps selection and pauses during a run started here. Fix stale state via `ReloadTask()`; never bind rows to a stale `TaskDocument`.
- `AppWindow`/`DisplayArea` sizes are physical pixels while XAML layout is logical. `FitToScreen` multiplies target logical size by `RootGrid.XamlRoot.RasterizationScale` and caps at 96% of work area. Review crops are white glyphs on transparent PNG; preview background is `#FF1B1B1B`, sizing explicit from pane size, refit on `SizeChanged`, never enlarged past 3x. The old "WinUI cannot present a frame" conclusion was a measurement artifact.
- Screenshot trap: PowerShell is DPI-unaware by default, so on a scaled display `GetWindowRect`/`PrintWindow` saw 1400x820 for a real 1750x1025 window and produced misleading white/cut captures. Call `SetProcessDpiAwarenessContext(-4)` first (`tools/probe_render.ps1` does). Screenshots prove rendering/geometry only; behaviour is verified by UI Automation on the live process: `AutomationElement.FromHandle` on `MainWindowHandle` (desktop-root enumeration misses WinUI windows), invoke real buttons, match names by prefix because labels include shortcuts (e.g. `确认原文 (Ctrl+Enter)`), then read `task.json`. `powershell -NoProfile -ExecutionPolicy Bypass -File tools/ui_click_test.ps1 "确认原文"` (optional second arg selects task file). Settings save/reopen and auto-OCR dialog prefill were verified thus; live Direct API dialogs and the system file picker were not.

## Verification, corpus and coverage gaps

- `tools/verify.sh` is the entry point. Full run: cleanup, build, unit tests, CLI exit codes, nine-film corpus if present, MCP e2e + probes (`damaged`, `args`, `recovery`, `reimport`, `rebuildfail`, `empty`, `run_isolation`), protocol/UTF-8 probes, concurrent writers, mock DeepSeek mapping, mutation check, 98-page full-film run + strict SRT validation. Logs in `/tmp/supocr-*.log`; scratch `.e2e-*` ignored. `--quick` skips mutation and full-film runs. Many e2e/probe scripts hardcode films under `SUPaa/`, so they need the local corpus (e.g. `e2e_scale.py` reads `SUPaa/海上花 (1998).sup`).
- `tools/mutation_check.sh` breaks 25 invariants one at a time (labels, blank text, empty page, re-import, export overwrite, overlap, leading fade, region keys, argument types, geometry, leases, RLE, colour range/channels, crop origin, palette update/id, spliced PTS, undecodable object, failed-page retry, regional export, plaintext key) and requires a test failure each. It rewrites `src/` and restores with `git checkout -- src`; refuses to start if `src/` is dirty or another run holds `/tmp/supocr-mutation.lock`. ~4 min; full `verify.sh` only; not in the unit suite. Other harnesses: `tools/e2e_mcp.py`, `e2e_race.py`, `e2e_rebuild.py`, `e2e_scale.py`, `e2e_direct.py`. `tools/validate_srt.py <file>` checks BOM-free output, consecutive numbering, valid timestamps, positive duration, non-decreasing non-overlapping cues, non-blank text and no literal backslash-n. `tools/IconGen` regenerates the 10-frame `supocr.ico` (16..256) and PNGs from code; `assets/supocr.svg` is editable source.
- Regression corpus `SUPaa/` holds nine real Blu-ray subtitle streams, gitignored and **not in this repo**; no test media is shipped (put local `.sup` under `samples/` to try). Recorded measurements (event/frame counts, 98 pages/1199 cues, 36/36 labels, etc.) are historical evidence tied to those files, not reproducible in a fresh clone. If present, every film must parse with zero warnings except `伦尼` (one expected spliced-stream warning at offset 116 around 600 s -> 0.042 s) and zero cues under 0.30 s. Any decoding/timeline change must be re-measured against all nine. `samples/README.md`: inspect `events(raw)` vs `events`, `durations` (p50 dialogue film ~2-3 s) and `short cues`.
- Known unverified/limited: live Direct API endpoints (mock only); real vision accuracy on agent pages (one manual 12/12-label, 0-misread measurement, not automated regression; empty-slot behaviour, 16/20-slot pages, cross-model consistency untested); the nine-film corpus never exercises cropped objects, palette-update-only or named-palette switching (synthetic tests do); per-sample full-file decode assertions are not in the unit suite; WinUI input is covered by scripted UI Automation, not unit tests; system file picker and real-endpoint dialogs untested. Desktop export can include unconfirmed rows; strict mode is opt-in, not default.
