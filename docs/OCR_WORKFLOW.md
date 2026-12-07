# OCR workflow

## Page layout

| Setting | Value | Why |
|---|---|---|
| canvas | 1920 x 1280 | stays under common vision downscale limits |
| glyph height | 60 px | below ~48 px, shape-adjacent characters start colliding |
| slots per page | 12 | 1280 / (60 + padding + separator) |
| label column | 120 px | four glyphs plus the gap, at 28 px glyph size |
| label glyph size | 28 px | cell 4 px, `#NNN` spans 8..100 px |
| label gap | 16 px | text origin at 136 px, clear of the label's last pixel |
| background | #1A1A1A | pure black over-thickens thin strokes |
| scale range | 0.3 .. 2.5 | title cards legitimately carry glyphs far above target |

Every setting is part of `PageLayoutOptions.CacheKey()`. Changing any of them changes the
page hash and invalidates cached results. `LayoutVersion` is bumped by hand when the
renderer changes; it is currently 2.

## Measured result

A page from a real feature film was read end to end. Recorded here because this is the
only evidence that the page format works:

| Metric | Result |
|---|---|
| canvas / slots | 1920x1280, 12 slots |
| page bytes | 228 KB PNG |
| label coverage | 12 / 12 (100%) |
| label misreads | 0 — every echoed label matched the printed one |
| two-line slots | 1 real two-line slot on a separate page, read correctly as two lines |
| label alignment on tall slots | label sits on the first line, not centred between them |
| text fidelity | all twelve lines transcribed correctly, including `（服气）` parentheses and the `"五进魁"` quotes |

Sample lines as rendered and read:

```
#003 输了么吃老酒嘛  对不啦！ 输掉么吃老酒呀！ 来来来
#004 我倒有点不服帖（服气）！
#007 "五进魁" 平局！ 平局！
```

## Defect found by this measurement

The first reading exposed a real layout bug: at 40 px label glyphs the label ran to
x=123 while text started at x=120, so the label and the first character overlapped
(`#001全富寿`). A reader can still recover labels from that, but nothing about it is
safe. Fixed by dropping the label glyph to 28 px (ending at x=100) and moving the text
origin to `LabelColumnWidth + LabelGap` = 136 px. `PageLayoutTests` now pins both
inequalities so the overlap cannot come back.

## Cost-driven layout: two presets

The reading modes bill differently, so they get different page geometry.

| Mode | Billing | Slots/page | Canvas | Pages | Avg bytes | Max bytes |
|---|---|---|---|---|---|---|
| Compact | per token | 8 | 1920x1280 | 147 | 162 KiB | 204 KiB |
| Agent (chat model) | per token | 12 | 1920x1280 | 98 | 219 KiB | 278 KiB |
| Document OCR (`/v1/tools/ocr`) | **per page** | 40 | 1920x3280 | **31** | 661 KiB | 756 KiB |

Measured on 海上花, 1199 events, all three presets, with `--mode`:

```bash
dotnet run --project src/SupOCR.Cli -- "SUPaa/海上花 (1998).sup" --pages out/m --mode document
```

The tall page cuts page count by 68% while total bytes move from 21 MB to 20 MB: the saving
under per-page billing comes from the `MaxSlots` cap, not from shrinking anything.

Compact exists for the opposite failure. Label loss is a real, observed behaviour of a chat
model on a crowded page, and the only two fixes are a smaller page or a different reader.
It costs 50% more calls than agent mode; that is the price of not losing rows.

Agent mode deliberately keeps 12. A chat model must echo one printed label per row; every
extra row is another chance to skip, renumber or hit an output limit, so a tall page buys
nothing (the agent bills per token) while risking the label contract. The two presets live
in `PageLayoutPresets` and are selected by `IOcrEngine.PreferredSlotsPerPage`.

## Agent contract

`supocr_get_page` returns:

- an `image` block: the composed page,
- a `text` block: `{ taskId, pageNumber, totalPages, width, height, labels }`.

`labels` maps `#001`.. to `EventId`. The agent must echo the label with each line.
`supocr_submit_ocr` drops unknown labels and reports them in `rejectedLabels`.

## Second defect found

A page carrying a real two-line slot showed the label centred across the whole slot, so
it landed between the two lines. Beside `好的` it read as if it belonged to that line;
beside the longer second line it read as if it belonged to that one. A taller slot is
twice the height, and centring across it is wrong by construction.

Fixed by centring the label inside **one glyph line** and clamping to the slot:

```csharp
int slotCentre = Math.Max(0, (sh - o.LabelGlyphSize) / 2);
int lineCentre = Math.Max(0, (o.GlyphTargetHeight - o.LabelGlyphSize) / 2);
int labelY = textY + Math.Min(lineCentre, slotCentre);
```

`LabelPlacementTests` asserts that a single-line and a double-line slot put the label at
the same height, so the label column reads as a column regardless of slot shape.

## Two-line reading, measured

The same page was read after the fix. The two-line slot was recovered as two lines in the
right order, and the eleven single-line slots on that page were unaffected. Region crops
keep the source's internal line offsets (a centred subtitle stays visually centred), which
is deliberate: cropping must not reflow text, because reflowing is exactly the kind of
change that lets a reader merge or split lines wrongly.

## Crop completeness, measured

A screenshot of the review pane showed a subtitle clearly cut off at the right edge, which
would be the worst kind of defect: the pipeline looks fine and silently feeds a reader a
hole. It was not a crop defect. `src/SupOCR.Cli` now has two whole-file checks that say so
with numbers instead of impressions:

| Check | Command | Result on 千惊万险 |
|---|---|---|
| extracted region box vs composited canvas ink | `--mismatch` | 0 / 596 sets differ by more than 2 px |
| decoded object ink touching a declared object edge | default output | 33 / 1126 (encoder padding, ink still inside) |
| decode warnings | default output | 0 |

The cut-off was the preview pane: the image was sized by `MaxWidth`/`MaxHeight`, which lets
a wide crop overflow the pane and be clipped by the ScrollViewer. It now sets an explicit
width and height from the pane's own size, refits on `SizeChanged`, and never enlarges past
3x. A reviewer sees the whole crop at a readable zoom.

## Agent channel, measured end to end

The agent path cannot be unit tested: only a vision model can say whether a composed page is
legible. It was therefore run for real on 海上花 (1199 events after merging), three pages,
36 labels, through the same MCP tools a live agent uses.

| Metric | Result |
|---|---|
| events / pages | 1199 / 98 at 12 slots |
| pages read | 3 (36 slots) |
| labels recovered | 36 / 36 |
| label misreads | 0 |
| text accepted on submit | 36 / 36, no rejected labels |
| SRT cues produced | 36, in PTS order |
| text fidelity | includes `（服气）`, `"五进魁"`, `（和我们）`, `……` |

Two readings were double-checked against the page image: `#004 我倒有点不服帖（服气）！`
keeps the parenthesis and the exclamation mark, and `#007 "五进魁" 平局！ 平局！` keeps the
quotes. Punctuation is the first thing a transcription drops, so it is the thing worth
checking.

```bash
python -u tools/fetch_pages.py TASK_ID OUT_DIR FIRST_PAGE LAST_PAGE
# writes OUT_DIR/qNNN.png for each composed page, then read the images
python -u tools/submit_agent_pages.py
```

## Third defect: the first cue of a film

The corpus check is "no cue under 0.30 s". After the label fixes it still reported one short
cue in 怒火救援 and one in 鳗鱼, both at the very start of the film.

The cause was in `EventMerger`'s transient absorption, which only ever looked backwards: a
short event extends the cue before it. At the start there is no cue before it, so a leading
fade step survived as a 0.08 s cue. The first fix handed the fragment's start to the next
cue, which still left the second step short when a fade arrived as a run of three.

Fixed by accumulating the whole leading run and giving its earliest start to the first real
cue, and only when the run is adjacent to it: a short event separated by a gap is a real
flash, and moving a later start across that gap would claim text that was not on screen.

Corpus after the fix, all nine files:

| File | Events | Fade frames merged | Cues under 0.30 s |
|---|---|---|---|
| 伦尼的故事 | 1832 | 50 | 0 |
| 千惊万险 | 569 | 27 | 0 |
| 怒火救援 | 1654 | 1038 | 0 |
| 成功的滋味 | 1378 | 44 | 0 |
| 擦鞋童 | 1157 | 15 | 0 |
| 日瓦戈医生 | 1669 | 3 | 0 |
| 海上花 | 1199 | 4 | 0 |
| 财色惊魂 | 1167 | 21 | 0 |
| 鳗鱼 | 985 | 121 | 0 |

## Still unverified

- **Empty-slot behaviour.** Whether a reader reports a missing label instead of shifting
  the remaining lines up a row. `supocr_submit_ocr` rejects labels that are not on the
  page and `PartialSubmissionLeavesOtherEventsUnfilled` pins that the untouched events
  keep their own text, so a skip cannot silently corrupt neighbours — but the observable
  failure was not triggered against a page with a deliberate gap.
- **Large-batch degradation.** Only 12 slots were tested; 16 or 20 may read worse.
- **Cross-model consistency.** One reader was tested, not a range of models.
