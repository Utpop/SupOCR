# Placement rules that the corpus cannot exercise

Every one of the nine sample films places its composition objects the same way: `cropped` is
false, the PCS x/y equals the window origin, and the crop rectangle is empty. Measured:

```
伦尼的故事 cropped=0    千惊万险 cropped=0    怒火救援 cropped=0
成功的滋味 cropped=0    擦鞋童 cropped=0      日瓦戈医生 cropped=0
海上花 cropped=0        财色惊魂 cropped=0    鳗鱼 cropped=0
```

That means the cropped branch never runs against real data, and a mistake in it costs nothing
until a file that uses it arrives. Two problems were found by reading the code against the
format:

**The crop rectangle was treated as an absolute position.** A cropped object addresses a slice
*inside its window*, so the window origin still applies. The implementation returned
`crop.X` alone, which is correct only when the window sits at 0,0.

**The rule existed in three places.** `CompositionObject.OriginX/OriginY` held the rule, but
the compositor and the region extractor each carried their own copy of the expression. Fixing
the helper would have changed nothing in either rendering path.

Both are fixed: one helper, called by both, and `CroppedObjectTests` asserts the offsets with a
window that is not at the origin — the case the corpus cannot produce.

## A second flag the corpus never sets

`paletteUpdateOnly` on a composition means "re-colour what is already on screen", not "show
something new". The decoder parsed the flag and never read it, so each palette update became a
display set, an event, and a subtitle candidate.

A constructed stream — one picture, one palette update, one clear — measured the difference:

| | Before | After |
|---|---|---|
| display sets | 3 | 2 |
| events (raw) | 2 | 1 |
| fade frames merged | 1 | 0 |

The old behaviour only looked harmless because the merger's shape similarity rejoined the two
events: the update carries the same object, so the ink matched. A palette update that changes
the ink enough would have survived as a bogus cue, and every fade step would have added one.

## What this says about the corpus

Nine films is good coverage for parsing, timing and region splitting, and no coverage at all for
feature flags they never set. `docs/TEST_PLAN.md` lists the same caveat for palette versioning
and palette-update-only compositions. A constructed case per flag is the only way to reach them.
