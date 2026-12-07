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
