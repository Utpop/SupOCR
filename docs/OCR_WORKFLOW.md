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
| two-line slots on the page | none (all single-line); line-break handling still unverified |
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

## Agent contract

`supocr_get_page` returns:

- an `image` block: the composed page,
- a `text` block: `{ taskId, pageNumber, totalPages, width, height, labels }`.

`labels` maps `#001`.. to `EventId`. The agent must echo the label with each line.
`supocr_submit_ocr` drops unknown labels and reports them in `rejectedLabels`.

## Still unverified

- **Two-line slots.** No page in the sample set produced a slot with a wrapped subtitle,
  so whether a model preserves the break is untested.
- **Empty-slot behaviour.** Whether a model reports a missing label instead of shifting
  the remaining lines up a row. The pipeline rejects unknown labels, so a shift shows up
  as rejected labels rather than silent corruption, but the failure mode is unmeasured.
- **Large-batch degradation.** Only 12 slots were tested; 16 or 20 may read worse.
- **Cross-model consistency.** One reader was tested, not a range.
