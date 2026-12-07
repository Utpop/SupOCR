# OCR workflow

## Page layout

| Setting | Value | Why |
|---|---|---|
| canvas | 1920 x 1280 | stays under common vision downscale limits |
| glyph height | 60 px | below ~48 px, shape-adjacent characters start colliding |
| slots per page | 12 | 1280 / (60 + padding + separator) |
| label column | 120 px | four glyphs of `#NNN` at 40 px |
| background | #1A1A1A | pure black over-thickens thin strokes |
| scale range | 0.3 .. 2.5 | title cards legitimately carry glyphs far above target |

Every setting is part of `PageLayoutOptions.CacheKey()`. Changing any of them changes the
page hash and invalidates cached results.

## Agent contract

`supocr_get_page` returns:

- an `image` block: the composed page,
- a `text` block: `{ taskId, pageNumber, totalPages, width, height, labels }`.

`labels` maps `#001`.. to `EventId`. The agent must echo the label with each line.
`supocr_submit_ocr` drops unknown labels and reports them in `rejectedLabels`.

## Verification explicitly not yet done

The page pipeline is verified structurally: pages compose, images decode, labels map. It
has **not** been verified that a live model reads a 12-slot page accurately. The first
real measurement must record, per page:

1. label coverage (target 100%),
2. per-line character error rate,
3. whether two-line slots keep their break,
4. whether an intentionally empty slot is reported missing instead of being skipped
   silently.

Until those numbers exist, page size 12 is a hypothesis, not a setting.
