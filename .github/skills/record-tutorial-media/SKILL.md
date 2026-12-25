---
name: record-tutorial-media
description: Record captioned screen clips and numbered, annotated screenshots of pyRevit tools in live Revit for docs pages. Covers the 1920x1080 stage, scripted mouse, highlight boxes, captions, privacy blur and embedding.
---

# Record tutorial media

Produces the screenshots and clips of a tool guide under `docs/tools/`. What a guide must contain (annotated still, numbered steps, clip, size, length, privacy) is owned by [Tutorial clips](../../../docs/contribute/documentation.md#tutorial-clips); this file is the how. Copy the structure of the Keynotes section [Placing Keynotes](../../../docs/tools/keynotes.md#placing-keynotes) and the `<video>` block of [Overkill](../../../docs/tools/overkill.md).

## Scripts

In `scripts/` next to this file; run with `powershell -NoProfile -ExecutionPolicy Bypass -File <script> ...`. The scripts have no comments, so this table is their documentation.

| Script | Use |
|---|---|
| `stage.ps1` | Dot-source it, then `Start-Rec -RevitProcessId <pid> [-LogPath <file>]`. Then `Set-Stage`, `Focus-Revit`, `Click-At x y`, `Click-Ui <name> [<ControlType>]`, `Move-Smooth`, `Drag-Select`, `Scroll-Wheel`, `Type-Slow`, `Send-Keys`, `Wait-Title <prefix>`, `Start-Capture <mp4> <seconds>`, `Wait-Capture`, `Write-Step`. Every click and key refuses to run unless the foreground window belongs to Revit. |
| `win.ps1` | `-ProcessId <pid> -Op list\|move\|close\|min\|front -TitleLike <pattern> [-X -Y -W -H]` for top-level windows of the process. |
| `shot.ps1` | `-Out <png>` captures the stage `0,0,1920,1080`; `-X -Y -W -H` or `-ProcessId <pid> -Title <pattern>` for a region or one window. |
| `compose.ps1` | `-In <mp4> -Out <mp4> -Steps <file>`: burns captions, highlight boxes and blurs into a clip. |
| `annotate.ps1` | `-In <png> -Out <png> -Steps <file>`: numbered red boxes and the legend strip below the picture. |
| `demo.js` | Inject into an output page with `evaluate_js`: a visible cursor and captions (`D.click`, `D.type`, `D.byText`, `D.caption`, `D.sleep`). |

Steps files, one step per line, fields separated by `|`, times in seconds from the start of the clip:

```
compose.ps1:    caption|0.3|4.3|1  Under Place: choose User, Element or Material
                box|1137|395|192|22|2.2|4.6
                blur|0|0|900|60|0|50
annotate.ps1:   mark|1|1137|395|192|22
                legend|1|Under Place: choose User, Element or Material
```

## Procedure

1. Start Revit with `pyrevit launch <clone> <engine> <year> --isolated --language=ENU` as a background process ([details](../../../docs/dev-guide.md#running-several-clones-at-the-same-time)). Use only the Autodesk sample models. Revert every edit to the open sample and close Revit with **No** to Save. Agents drive it through MCP as in [Testing agent skills and library changes through MCP](../../../docs/testing.md#testing-agent-skills-and-library-changes-through-mcp).
2. `Start-Rec -RevitProcessId <pid> -LogPath steps.log` once, then `Set-Stage`: most readers have a 1920x1080 screen, and a larger one shows a ribbon and model at sizes nobody else sees. Check the result with `win.ps1 -Op list`. Close stale "Agent: ..." windows. Leave pyRevit windows as they open; move one only if it opens outside the stage.
3. Take a still with `shot.ps1`, crop it to the window or section the page talks about, and run `annotate.ps1` for a procedure.
4. For a clip, write the steps first: the control, a caption of 7 to 10 words and 2 to 6 s for Revit to redraw. Then `Start-Capture raw.mp4 <seconds>` with a few seconds more than the steps need (ffmpeg stops at that time), run the steps with `Click-At`/`Click-Ui`, call `Write-Step` before each, and `Wait-Capture`. Prefer fixed coordinates: UIA lookups take about 15 s in a dockable pane.
5. Write the `compose.ps1` steps from `steps.log`: a `caption` per step and a `box` around the control from 0.5 s before its click until the caption ends. Speed up long waits with an extra `ffmpeg -vf setpts` pass.
6. Check a contact sheet of 6 to 8 frames (`ffmpeg -ss <t> -i clip.mp4 -frames:v 1 -vf scale=960:-2 f<t>.png`, then `hstack`/`vstack`), including the last step.

## Driving each kind of UI

| Target | How |
|---|---|
| Ribbon, click not the point | `uiapp.PostCommand(LookupCommandId("CustomCtrl_%CustomCtrl_%CustomCtrl_%pyRevit%<Panel>%<Pulldown>%<Button title>"))` from an MCP run, only for commands that do not change the model: the command runs after the run ends, outside its approval. |
| Ribbon, clip shows the click | `Focus-Revit`, then `Click-Ui "<name>"` or `Click-At`. |
| pyRevit WPF window | `Click-Ui "Nudge" "RadioButton"`. `win.ps1` does not list it; move it with the form's `Left`/`Top` from `script.get_envvar("<WINDOW_KEY>")`. Read the state back from the form to prove the click landed. |
| Dockable pane | `Find-Ui` finds its controls (slowly), `Click-At` presses them. |
| Output window page | `demo.js` for in-page clicks. For a real click, use `getBoundingClientRect()` plus `window.screenX`/`screenY` as the point, after `win.ps1 -Op front`. Those are CSS pixels: multiply by `window.devicePixelRatio` (untested above 100% scaling). |
| Model canvas, native dialog | Real mouse only; see the traps. |

An agent run's `script.get_output()` has no page. Use `ScriptOutput.GetDefault()` from `pyrevit.runtime.types`, with `.show()`, `.window.WaitReadyBrowser()` and `.evaluate_js(...)`, and keep it in `sys.modules["<name>"]` for later runs. Write a `demo.js` sequence as one async IIFE with try/catch, log steps to `window.__demoLog` and end with `window.__demoDone = true`; it only advances while no run holds the UI thread.

## Privacy pass

Play every clip from start to end and look at every still. Output window and Section Box Preview title bars show `<machine>\<user>`: blur them with `blur|x|y|width|40|start|end`, taking the rectangle from `win.ps1 -Op list`. Do not move windows off screen to hide them. Also check status bars with file paths and author columns.

## Traps

- Do not auto-answer native Yes/No dialogs with a watcher script: it leaves Revit modal and every MCP call returns `revit_busy`. Stub `forms.alert`, capture the dialog as a still, or click it yourself.
- A synthetic Shift key is not seen by WPF, so Shift-click cannot be scripted.
- Output page handlers run after the run that triggered them ends; read the result in the next run.
- Placing needs real clicks; Revit ends the tool on Esc twice, and only after a canvas click gave it focus.
- Never screen-capture an output window to take its picture; use `CoreWebView2.CapturePreviewAsync`.
- Revit's "Project Not Saved Recently" reminder blocks MCP calls with `revit_busy`; dismiss it.
- Capture from a clone of the branch the page documents, and re-take a clip when its control changes.
