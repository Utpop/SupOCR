# Application icon

Unpackaged WinUI takes the window and taskbar icon from two places: the executable's icon
resource, and `AppWindow.SetIcon`. Both point at the same artwork.

| File | Role |
|---|---|
| `assets/supocr.svg` | source of truth, human-editable, 256x256 viewBox |
| `src/SupOCR.App/Assets/supocr.ico` | 10 frames (16..256), PNG-compressed, compiled into the exe |
| `src/SupOCR.App/Assets/supocr-NNN.png` | per-size frames, for documentation and store assets |

Regenerate with:

```bash
dotnet run --project tools/IconGen -- src/SupOCR.App/Assets
```

The generator draws the mark in code rather than rasterising the SVG, because the only SVG
rasteriser on this host is a browser and a build step should not need one. The mark is
deliberately three shapes: two stacked cue bars and an accent rule. Earlier drafts packed a
label column, an arrow and three text weights into 256 px; at 32 px that read as noise, so
everything that does not survive an 16 px taskbar slot was removed.
