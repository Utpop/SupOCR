# Verifying the desktop app

A screenshot proves a window renders. It does not prove a button is wired, that the state it
writes is visible, or that the list refreshes. `tools/ui_click_test.ps1` closes that gap: it
walks UI Automation from the app's own window handle, invokes the real Button, and then reads
`task.json` to see the decision the click produced.

```bash
bash tools/start-app.sh            # or launch the built exe with SUPOCR_DATA set
powershell -NoProfile -ExecutionPolicy Bypass -File tools/ui_click_test.ps1 "确认原文"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/ui_click_test.ps1 "下一条"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/ui_click_test.ps1 "接受建议"
```

## Why the handle, not the desktop tree

A WinUI 3 window is not reliably enumerable as a child of the desktop root; searching there
returned nothing on this host while the window was plainly visible.
`AutomationElement.FromHandle` on the process's `MainWindowHandle` always resolves.

Matching is by **prefix**, not by exact label: the buttons carry their shortcut in
parentheses (`确认原文 (Ctrl+Enter)`), and an exact-name search silently finds nothing.

## What was actually verified

| Action | Button state observed | Effect on `task.json` |
|---|---|---|
| 确认原文 on a fresh row | enabled → becomes disabled | `Manual` 0 → 1, `FinalText` = the OCR text |
| 下一条 | enabled | no decision; selection moves |
| 接受建议 on a row with a proposal | enabled only with a proposal | `Manual` 2 → 3, text = the proposal |
| 确认原文 on an already-confirmed row | disabled | — |
| footer after three decisions | — | `已确认 3 · 待校对 1196 · 有建议 1` |

## A defect this found

The first clicked confirmation wrote to disk and changed nothing on screen: the footer stayed
at `已确认 0` and the row colour never moved. `MainWindow` kept the `TaskDocument` it loaded at
open time, and every mutation wrote a fresh document through `TaskService` while the view kept
rebuilding rows from the stale in-memory copy.

Fixed by reloading the document before rebuilding the row set (`ReloadTask()`), called from
every path that mutates a task. The same bug would have made a reviewer confirm the same row
twice and think the tool was ignoring them.

## Still unverified through the UI

- The Direct API dialogs. They need a real endpoint and a key; the runners underneath them are
  covered by `tools/e2e_direct.py` against a geometry-accurate mock.
- The import dialog's file picker: it is a system dialog, and driving it means scripting the
  shell rather than the app.
