# Operations that used to destroy work

Two operations replaced files without asking. Both are normal user actions, and both were
silent about what they discarded.

## Re-importing a file over its own task

The task id is derived from the source path, so opening the same SUP twice lands on the same
task. `CreateTask` wrote a fresh document over the old one.

Measured with `tools/probe_reimport.py`:

```
before second import: {"pages": 15, "ocrResults": 40, "confirmed": 1, "manualDecisions": 1}
second import:        {"pages": 47, "ocrResults": 0,  "confirmed": 0, "manualDecisions": 0}
```

Forty recognised rows and a human decision, gone, with no prompt anywhere. The file picker
does not know what is already in the store, so nothing warned the user either.

`TaskBuildOptions.AllowOverwrite` is now off by default and the refusal names what would be
lost:

```
task imp already holds 40 recognised rows and 1 human decisions; re-importing would discard
them. Use supocr_rebuild_pages to change the page layout, or pass allowOverwrite to start over.
```

`RebuildPages` passes the flag, because it is the one caller that snapshots the document and
restores every row afterwards — that is the entire point of the call.

## Exporting onto an existing file

`SrtWriter.Write` replaced whatever was at the path. A save picker chooses where a file goes;
that is not permission to destroy what is already there, and a user pointing at the wrong
folder loses a file they may not have another copy of.

`ExportSrt` now refuses a non-empty destination unless `allowOverwrite` is set. A zero-byte
file is still writable, because that is what a picker sometimes pre-creates and there is
nothing to lose.

Both guards are covered by tests (`ReimportGuardTests`, `ExportOverwriteTests`), including the
case that matters most: after a refusal, the original data is still intact.

## A page that came back empty

A reader that returns nothing usable is the most common real failure: prose instead of the
requested rows, an output limit, or a page it simply could not read. Two things were wrong.

**Whitespace was accepted as text.** A row of spaces counted as a transcription, so
`accepted` reported success while the export had nothing to write. Rejected now.

**A page with no usable rows was still marked Submitted.** That is the worse one: the task
then reported `pendingPages: 0` and dropped out of the work queue with every row on it still
empty. Measured before the fix:

```
no rows at all        accepted=0 rejected=[]                 pendingPages=14 ocrResults=0
rows with blank text  accepted=3 rejected=[]                 pendingPages=14 ocrResults=3
unknown labels only   accepted=0 rejected=['#900']           pendingPages=14 ocrResults=3
```

A page now stays Pending unless at least one of its slots carries non-blank text, so an
unreadable page keeps coming back until it is actually read. After the fix all three cases
leave `pendingPages=15` and `ocrResults=0`: nothing was consumed.

## A file that no player can show

`ExportSrt` counted issues and wrote the file anyway. Measured with `tools/probe_edges.py`
on a document built to be awkward:

```
1  00:00:00,000 --> 00:00:01,000
2  00:00:01,000 --> 00:00:02,000
3  00:00:01,500 --> 00:00:03,000     <- starts inside cue 2
4  00:00:03,333 --> 00:00:03,333     <- zero length
```

Cue 3 overlaps cue 2, and cue 4 has no duration at all. Players flicker, drop a line, or draw
the next line over the current one.

Timestamps belong to the container and no model may change them — but a cue that runs into
the next one is a defect in the file being written, not a fact worth preserving. The export
now clips an end to the next start, gives a zero-length cue the shortest span the format can
express (1 ms), and sorts by start. The same document now produces:

```
1  00:00:00,000 --> 00:00:01,000
2  00:00:01,000 --> 00:00:01,500
3  00:00:01,500 --> 00:00:03,000
4  00:00:03,333 --> 00:00:03,334
```

`tools/validate_srt.py` reads the produced file independently of the writer and applies the
rules a player relies on: consecutive numbering, no zero-length cue, no overlap, no blank
text, no literal backslash-n. It reports 0 problems on both the awkward document and the
1199-cue full film.

## A wrong argument answered with a default

A model calling these tools can easily send `"1"` where `1` is expected. `ArgString` and
`ArgInt` used to swallow a type mismatch and return null, which every caller read as "not
supplied" and replaced with a default. Measured with `tools/probe_args.py`:

| Call | Before | After |
|---|---|---|
| `pageMode: 40` | accepted, ran in agent mode | `argument 'pageMode' must be a string, got a number` |
| `taskId: 12345` | accepted, derived an id from the path | `argument 'taskId' must be a string, got a number` |
| `pageNumber: "1"` | `page not found: 0` | `argument 'pageNumber' must be an integer, got a string` |
| `pageNumber: true` | `page not found: 0` | `argument 'pageNumber' must be an integer, got a boolean` |
| `pageNumber: 1.0` | worked | still works: a whole-number double is an integer |

The first two are the dangerous ones: they *succeeded*, so nothing told the caller its request
had been reinterpreted. The page-number cases at least failed, but with a message about a page
that was never asked for.

An empty preview is now explained instead of returning `{"srt":""}`, which read as a broken
tool rather than "nothing has been recognised yet":

```json
{"srt":"","cues":0,"recognised":0,"missingText":573,"note":"no row has text yet; nothing was recognised for this task"}
```
