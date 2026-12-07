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

The second argument selects the task file to inspect, because a real task's first row is often
already confirmed and that disables the button under test.

## Why the handle, not the desktop tree

A WinUI 3 window is not reliably enumerable as a child of the desktop root; searching there
returned nothing on this host while the window was plainly visible.
`AutomationElement.FromHandle` on the process's `MainWindowHandle` always resolves.

Matching is by **prefix**, not by exact label: the buttons carry their shortcut in parentheses
(`确认原文 (Ctrl+Enter)`), and an exact-name search silently finds nothing.

## Screenshots: the DPI trap

A window was captured as blank white for several rounds and the conclusion drawn was that the
WinUI compositor could not present frames in this session. That was wrong.

PowerShell is DPI-unaware by default. On a 125 % display `GetWindowRect` reported 1400×820 for
a window that is really 1750×1025, and `PrintWindow` then drew the scene into a bitmap at the
wrong scale, cropping the right edge and shrinking everything. The visible symptoms — missing
toolbar buttons, a preview that looked cut off — were artefacts of the measurement, not of the
app.

```powershell
# -4 is DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2. Without it every capture is wrong.
[void][Cap]::SetProcessDpiAwarenessContext([IntPtr]-4)
```

With that one line the capture is 1750×1025 and shows the whole window: list, preview, the
three text panes and the footer. `tools/probe_render.ps1` is that capture, kept so the next
person does not repeat the investigation.

Two rules follow. Measure the window with a DPI-aware process before concluding anything about
layout. And never take a screenshot as evidence of a *behaviour* — the click test exists because
a picture cannot tell you whether a decision was written.

## A preview that looked truncated

Subtitle crops keep the subtitle's own colours: white glyphs on a transparent background. On the
light page background that reads as almost nothing, which looks exactly like a clipped capture.
Reading the PNG directly settled it — 302×61, 9688 pixels of `A0 R0 G0 B0`, 2895 of
`A254 R254 B254` — the image was complete and the background was transparent.

The preview pane is now `#FF1B1B1B`. Subtitles are white-on-dark by nature, so the pane shows
them the way a viewer sees them.

## What was actually verified

| Action | Button state observed | Effect on `task.json` |
|---|---|---|
| 确认原文 on a fresh row | enabled → becomes disabled | `Manual` 0 → 1, `FinalText` = the OCR text |
| 下一条 | enabled | no decision; selection moves |
| 接受建议 on a row with a proposal | enabled only with a proposal | `Manual` 2 → 3, text = the proposal |
| 确认原文 on an already-confirmed row | disabled, `Invoke` raises `ElementNotEnabledException` | — |
| 设置 → 保存 | — | `settings.json` written, key stored as `dpapi:` |
| 设置 → reopen | — | all four values restored, key masked |
| 自动识别 after saving | — | endpoint field pre-filled from the settings file |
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

- The Direct API dialogs against a real endpoint. They need a key; the runners underneath them
  are covered by `tools/e2e_direct.py` against a geometry-accurate mock.
- The import dialog's file picker: it is a system dialog, and driving it means scripting the
  shell rather than the app.
