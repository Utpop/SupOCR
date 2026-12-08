---
name: supocr-agent-ocr
description: Reads SUP/PGS image subtitles into text with the agent own vision, proofreads the result, and exports a validated SRT. Use when asked to run supocr, to OCR a .sup file, to turn SUP into SRT, or when a subtitle file is named alongside a request to recognize, proofread, or export it.
compatibility: Needs the SupOCR repo built (dotnet), a writable task store, and a host whose model can read images returned as tool output. One page is read per vision call; a feature film is 100+ calls.
---

# SupOCR agent OCR

Reads a SUP/PGS subtitle file into text using the agent's own vision, proofreads it, and writes an SRT whose timestamps never left the parser.

- **IS:** the agent-driven OCR channel end to end: create the task, read composed page images, submit labels, proofread against the source crops, export and verify.
- **IS NOT:** the per-page billed Direct API channel (the app's 自动识别 button drives that), the desktop review UI, or subtitle timing work — PTS belongs to the parser and no model output may change it.

## Invocation

This skill is model-invocable: it appears in the host catalog, and the `skill` tool loads it by name. Trigger it when a request matches the description above:

```
跑 supocr 成功的滋味
supocr 识别 海上花，然后校对导出
用 supocr 把 <file>.sup 转成 SRT
```

A named .sup file plus a request to recognize, proofread, or export is enough. Without a film name or a subtitle file, it is an ordinary file task.

If a host shows this skill but refuses to load it, the frontmatter still carries `disable-model-invocation: true`; the host treats such skills as user-only, keeps them out of the catalog, and rejects them at the `skill` tool. Delete that line; it is a per-host policy switch, not a feature of the pipeline.

## Where it lives

The source of truth is `skills/supocr-agent-ocr/` in the SupOCR repo. Install it by copying
that directory to the host's skills location (`~/.dsh/skills/` here); both copies resolve the
repo the same way, by walking up for `src/SupOCR.Mcp`, so neither needs editing after a move.

## The pipeline

Each step is one process and one MCP server; state lives in the task document on disk, so steps can be interleaved with vision reads and nothing has to stay resident.

```bash
# Repo copy; an installed copy uses $HOME/.dsh/skills/supocr-agent-ocr/scripts instead.
S="skills/supocr-agent-ocr/scripts"
F="tools/ocr-pages"

bash "$S/supocr_start.sh" "成功的滋味"          # -> {taskId, pages, file, ...}
python "$S/supocr_pipeline.py" next --task-id ID --count 12 --out "$F"   # -> page paths + label map
# ... read the PNGs, submit ...
python "$S/supocr_pipeline.py" submit --task-id ID --payload batch.json
python "$S/supocr_pipeline.py" status --task-id ID
python "$S/supocr_pipeline.py" rows --task-id ID --out rows.tsv
python "$S/supocr_pipeline.py" fix --task-id ID --payload fixes.json
python "$S/supocr_pipeline.py" verify --task-id ID --out out.srt
```

`verify` is the completion gate: it walks every review row, exports, and exits 1 with the reasons if any page is unread, any row is blank, or any row lacks a timestamp. A run is done when it exits 0.

### Reading a page

`next` returns `{page, path, width, height, labels}`. Open the PNG and transcribe **by label**, never by row order: the page holds 12 crops stacked with `#001`..`#012` printed beside them, and the map from label to event is what keeps text on the right cue.

- One label, one crop, one subtitle line. A two-line crop is one cue with `\n`.
- Keep the source's own characters. Full-width punctuation, `……`, `——`, and speaker dashes (`- A - B`) are part of the subtitle.
- Never invent text for a crop that is blank; leave the label out and say so.

`submit` takes `[{"page": 1, "rows": [{"label": "#001", "text": "..."}]}]`. An unknown label is rejected and reported, not guessed.

Carry `compositionToken` from `next` into each payload entry:

```json
[{"page": 1, "compositionToken": "…", "rows": [{"label": "#001", "text": "…"}]}]
```

The token names the page set the labels came from. Two runs over one film share a task id, and
the second replaces every page and label; a submission built against the first then lands on
the second's pictures. With the token that submission is refused and the page has to be
fetched again, which is the only cheap moment to notice. Omitting it still works for old tasks.

`submit` also answers with `suspectRows`: rows whose text carries more lines than their own
crop has ink bands. A one-band crop cannot hold two lines, so such a row was not read from the
picture it was filed under. The text is stored and the row is named — check it against the crop
before calling the run done.

### Proofreading

Read `rows.tsv` — `index, eventId, regionIndex, cropPath, ocrText` — and check every row. Then verify any doubtful row against its own crop before changing it:

```
<data>/tasks/<id>/regions/<eventId>.png        region 0
<data>/tasks/<id>/regions/<eventId>^1.png      region 1, and so on
```

Use the `cropPath` column rather than building the name: an event that holds two blocks has one
crop per block, and the first block's picture says nothing about the second's.

The rule that matters: **fix only what the source image contradicts.** A reading that looks wrong to you but matches the crop is the film's own text — an idiom written unusually, a regional spelling, a character stuttering. Correcting those is not proofreading, it is rewriting someone else's subtitle.

Send corrections through `fix`, which records them as human decisions and keeps the OCR text, the proposal and the final text separate.

### Export

`verify` writes the SRT with `allowUnconfirmed`, so every row with text is included. Confirm rows individually only when the user wants a reviewed-only export.

## Evidence to report

- pages submitted / total, rows, blank rows, cues, and the `problems` array from `verify`
- every correction, with the crop it was checked against
- every doubtful row left unchanged, and why
- structural counts: overlaps, zero-length cues, backward jumps, cue numbering

## Gotchas

- **A film is 100+ vision calls.** Read 8-12 pages per turn; a 12-slot agent page holds 12 cues.
- **Page mode is baked into the images.** `agent` is 12 slots at 1920x1280 for a chat model; `document` is 40 slots for a per-page endpoint. Mixing them means rebuilding, which re-parks every page as pending.
- **Re-running `start` discards stored text.** The MCP server refuses unless `allowOverwrite` is set; the script sets it, so never re-run `start` on a task that has text unless starting over is the point.
- **`start` on a film already read** reuses the task id and wipes it. Use `status` first.
- **The desktop app watches the task file.** If it is open on the same store it reloads automatically; that is expected, not a conflict.
- **A host can hide the skill even when it is installed.** `disable-model-invocation: true` makes a skill user-only: the host keeps it out of the catalog and the `skill` tool answers `not available for model invocation`. Keep that line out of this file. After editing an installed copy, the host's skill cache only refreshes when the file changes through the host's own write path; a copy made by a script leaves the old policy in place until the host re-reads it.
- **Timestamps are the parser's.** No model output may alter start or end times; the exporter clips overlaps and floors every cue at 1 ms.
- **An event with no page slot is not always a hole.** Two events can share one bitmap; the second is an alias and is read once, then copied. `status` reports only genuine orphans under `eventsWithoutRegions`, and `verify` fails while any remain — those have no picture at all and would export as text nobody read.
- **One cue can hold two blocks.** A lyric line at the top and a dialogue line at the bottom are one composition, split into two regions and joined back into one cue. It is not a parser merge bug: the canvas shows both. Check with `--at <pts>` on the CLI, which dumps the composed frame beside every split region.
