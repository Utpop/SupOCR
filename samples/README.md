# samples

Put `.sup` / `.pgs` files here to try the tools:

```bash
dotnet run --project src/SupOCR.Cli -- "samples/your-file.sup"
dotnet run --project src/SupOCR.Cli -- "samples/your-file.sup" --pages out/pages
```

These files are not committed. The regression measurements recorded in the docs were
taken against nine real Blu-ray subtitle streams that are not redistributable, so the
repository ships no test media. Any change to the timeline or decoding path has to be
re-measured against local samples before it is trusted.

What to look for in a sample:

- `events(raw)` vs `events` — a large gap means many fade frames were merged, which is
  normal; a tiny gap on a film with visible fades means merging failed.
- `short cues` — should be 0 or near 0. A few dozen means cross-fade transients are not
  being absorbed.
- `p50` duration — a normal dialogue film sits around 2 to 3 seconds.
