---
name: record-tutorial-media
description: Record captioned screen clips and numbered, annotated screenshots of pyRevit tools in live Revit for docs pages. Covers the 1920x1080 stage, scripted mouse, highlight boxes, captions, privacy blur and embedding.
---

# Record tutorial media

Use this skill to produce the screenshots and clips of a tool guide under `docs/tools/`, so that every guide looks the same whoever made it. The style rules (size, length, privacy) are owned by [Tutorial clips](../../../docs/contribute/documentation.md#tutorial-clips); this file is the how.

A procedure in a guide has three parts, in this order, as in the Keynotes page, section "Placing Keynotes":

1. One annotated still: the window with a red numbered box on each control the steps use, and a legend strip below it.
2. A numbered list of the same steps in the page text, with the same numbers as the still.
3. A short captioned clip that performs the steps, embedded with the `<video>` block below.

Files go to `docs/assets/tools/<tool>/<name>.png` and `<name>.mp4`.

```html
<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/<tool>/<name>.mp4" type="video/mp4">
  <a href="../../assets/tools/<tool>/<name>.mp4">Recording of the steps above</a>
</video>
```

Follow the sentence under the video with one line that says what the clip shows (which model, which result).

## Scripts

All in `scripts/` next to this file. Run them with `powershell -NoProfile -ExecutionPolicy Bypass -File <script> ...`; `pwsh` works too. The scripts contain no comments on purpose; this table is their documentation.

| Script | Use |
|---|---|
| `stage.ps1` | Dot-source it (`. .\stage.ps1`), then `Start-Rec -RevitProcessId <pid> [-LogPath <file>]`. `Set-Stage` (Revit to 0,0 at 1920x1080, real cursor out of the stage), `Focus-Revit`, `Move-Smooth`, `Click-At x y`, `Click-Ui <name> [<type>]` (UIA lookup, then a real click), `Drag-Select`, `Scroll-Wheel`, `Type-Slow`, `Send-Keys`, `Wait-Title <prefix>`, `Start-Capture <mp4> <seconds>` / `Wait-Capture`, `Write-Step` (timestamps for the caption file). Every click and key refuses to run unless the foreground window belongs to the Revit process. |
| `win.ps1` | `-ProcessId <pid> -Op list\|move\|close\|min\|front -TitleLike <pattern> [-X -Y -W -H]`: handle any top-level window of the process. |
| `shot.ps1` | `-Out <png>` captures the stage region `0,0,1920,1080` of the screen (or `-X -Y -W -H`, or `-ProcessId <pid> -Title <pattern>` for one window). |
| `compose.ps1` | `-In <mp4> -Out <mp4> -Steps <file>`: burns captions, highlight boxes and privacy blurs into a clip. |
| `annotate.ps1` | `-In <png> -Out <png> -Steps <file>`: draws numbered red boxes and the legend strip below the picture. |
| `demo.js` | Inject into a pyRevit output page with `output.evaluate_js(open(path).read())`: a visible cursor, click ripple and captions (`D.click`, `D.type`, `D.byText`, `D.caption`, `D.sleep`) for pages that need no real mouse. |

`compose.ps1` steps file, one step per line, fields separated by `|`, times in seconds from the start of the clip:

```
caption|0.3|4.3|1  Under Place: choose User, Element or Material
box|1137|395|192|22|2.2|4.6
blur|0|0|900|60|0|50
```

`annotate.ps1` steps file:

```
mark|1|1137|395|192|22
legend|1|Under Place: choose User, Element or Material
```

A mark's number tab sits at the right end of the box, and moves to the left end when the box is at the right image edge.

## 1. Prepare the session

- Start Revit from your clone with `pyrevit launch <clone> <engine> <year> --isolated --language=ENU` (see [Running several clones at the same time](../../../docs/dev-guide.md#running-several-clones-at-the-same-time)). English strings keep every guide readable. Run it as a background process. If an agent drives the session, select it with the `revit` argument of the MCP tools, as in [Testing agent skills and library changes through MCP](../../../docs/testing.md#testing-agent-skills-and-library-changes-through-mcp).
- Use only the Autodesk sample models (Snowdon Towers under `C:\Program Files\Autodesk\Revit <year>\Samples`) or synthetic content. Note every edit you make to the open sample, revert it before the next take, and close Revit with **No** to the Save dialog.
- Close leftover windows (`win.ps1 -Op list`, then `-Op close`): stale "Agent: ..." run windows and the startup window.
- Revit's "Project Not Saved Recently" reminder appears every 30 minutes and blocks MCP calls with `revit_busy`. Dismiss it; never change the option behind it.

## 2. The stage

Most readers have a 1920x1080 screen. Record that, not your own monitor: a maximized Revit on a larger screen shows a ribbon, browser and model at sizes nobody else sees, and the text becomes unreadable once the page scales the clip down.

- `Set-Stage`: Revit at `0,0`, 1920x1080, not maximized. Revit may enforce a minimum window size, so check the result with `win.ps1 -Op list` and a still. If a dialog does not fit, shrink the content, not the stage.
- Leave pyRevit windows as pyRevit opens them, with their normal title bar and size, because that is what a reader sees. Only if one opens outside the stage, move it fully inside (`win.ps1 -ProcessId <pid> -Op move -TitleLike '<title>' -X <x> -Y <y> -W <w> -H <h>`, `-Op list` prints its rectangle). The title bar of an output window shows the machine and user name; it is blurred afterwards, see the privacy pass.
- The capture region is always `0,0,1920,1080`, no scale filter. Keep captions and key content above y 1040, because a real 1080p screen has a taskbar there.
- Take one still with `shot.ps1` and look at it before recording: ribbon and window text must be readable at 1920 wide, and the interesting part of the model must be visible.

## 3. Stills

`shot.ps1 -Out <png>` for the stage, or `-ProcessId <pid> -Title '<pattern>'` for one window. Crop to the window or section the page talks about (`ffmpeg -i in.png -vf crop=W:H:X:Y out.png`) and keep the title bar out of the crop unless the page needs it; if it stays, blur it. Then `annotate.ps1` for a procedure.

Never use a screen capture of an output window to take its picture: it records whatever is on top of your desktop. Take WebView2 pages with `CoreWebView2.CapturePreviewAsync` instead, and check with Win32 `IsWindowVisible` that the window is where you think.

## 4. Clips

1. Write the choreography first: a list of steps, each with the control to press, a caption of 7 to 10 words and a wait of 2 to 6 seconds for Revit to redraw. Total length 20 to 60 seconds.
2. `Start-Rec -RevitProcessId <pid> -LogPath steps.log`, `Start-Capture raw.mp4 <seconds>`, then run the steps with `Click-At`, `Click-Ui`, `Type-Slow`, calling `Write-Step "<caption>"` before each. `Start-Capture` records for exactly `<seconds>` and then ffmpeg stops; steps that run later are not in the clip, so give the take a few seconds more than the choreography needs. `Wait-Capture` waits for that end and throws if ffmpeg failed. Use fixed pixel positions where you can; UIA lookups can hang while Revit is busy, so poll window titles with `Wait-Title` rather than UIA descendants.
3. Turn `steps.log` and the highlight positions into a `compose.ps1` steps file: a `caption` per step, a `box` around the control from about 0.5 s before its click until the caption ends, and a `blur` for anything private (below).
4. `compose.ps1 -In raw.mp4 -Out <name>.mp4 -Steps compose.txt`. Output is H.264, 15 fps, no audio, about 1 MB per 50 s. If a wait is long (a check that runs for a minute), speed it up in post with an extra `ffmpeg -vf setpts` pass on that segment rather than showing it all.
5. Look at it: extract 6 to 8 frames (`ffmpeg -ss <t> -i clip.mp4 -frames:v 1 -vf scale=960:-2 f<t>.png`), join them with `hstack`/`vstack` into one contact sheet and read that. Check that the last step is in the sheet, and the page's own state too (`window.__demoLog`, `window.__demoDone` for `demo.js` runs).

In-page choreography with `demo.js`: inject it, then write the sequence as one async IIFE in a single `evaluate_js` call, wrap it in try/catch, log each step to `window.__demoLog` so a silent stop shows where it died, and set `window.__demoDone = true` as its last statement (`demo.js` does not set it). Find elements by structure or text at the moment of use, never by an index captured earlier, because the report re-renders. `D.click` uses the native `el.click()`; a synthetic click event on a checkbox does not register.

## Driving each kind of UI

All rows were run live on Revit 2026 in an isolated session. `Find-Ui` searches the Revit process's windows with UIA and takes about 1 s for the ribbon and for pyRevit windows, but about 15 s for a dockable pane: find the control once, then reuse its coordinates with `Click-At`.

| Target | How |
|---|---|
| Ribbon button, when the click is not the point | Start it without the mouse: `uiapp.PostCommand(LookupCommandId("CustomCtrl_%CustomCtrl_%CustomCtrl_%pyRevit%<Panel>%<Pulldown>%<Button title>"))` from an MCP run (a button directly in a panel has one `CustomCtrl_%` less). |
| Ribbon tab or button, when the clip shows the click | `Click-Ui "<name>"`, or `Click-At` with fixed coordinates; both are real clicks. Run `Focus-Revit` first. |
| pyRevit WPF window (Section Box Navigator and similar) | `Click-Ui "<name>" "<ControlType>"`, for example `Click-Ui "Nudge" "RadioButton"`. `win.ps1` does not list it because it lives under Revit's own window; position it from an MCP run with the form's `Left`/`Top` (`script.get_envvar("<WINDOW_KEY>")`). A window that docks to it, such as the Section Box Preview, follows. Read the state back from the form to prove the click landed. |
| Dockable pane | Its controls are in the UIA tree, so `Find-Ui` finds them (slowly), and `Click-At` presses them. Panes sit inside Revit's frame, so nothing needs moving. |
| pyRevit output window (WebView2 page) | `demo.js` for in-page clicks with its own cursor. For a real mouse click, take the element's rectangle from the page (`getBoundingClientRect()`) add the page's `window.screenX` and `window.screenY` (both already include the window position and its title bar), and multiply the sum by `window.devicePixelRatio`, because `Click-At` takes physical pixels. Run live at 100% scaling only, where the factor is 1; check that the click landed on a higher scaling. Bring the window to the front with `win.ps1 -Op front` first, because `Focus-Revit` raises the Revit window over it. |
| Model canvas (placing, picking) | Real mouse only, see the traps. |
| Native Revit dialog | Not scripted; see the traps. |

In an agent run, `script.get_output()` is a plain-text stand-in without a page. To drive a real output page from an MCP run use `from pyrevit.runtime.types import ScriptOutput; out = ScriptOutput.GetDefault()`, then `out.show()`, `out.window.WaitReadyBrowser()`, `out.window.Left/Top/Width/Height` and `out.evaluate_js(...)`. Keep the object alive for later runs with `sys.modules["<name>"]`; an async `demo.js` sequence only advances while no run holds the UI thread, so read its `window.__demoDone` in the next run.

## 5. Privacy pass

Before anything is committed, look at every still, play every clip from start to end at normal speed (a contact sheet misses notifications and windows that open and close between frames), and check for:

- user name, machine name, home path and server address: title bars of output windows, status bars with file paths, the author column of tool lists, recent-file lists;
- anything outside the sample model.

Fix it at the source where that does not change what the reader sees (put the sample file under `C:\Users\Public\Documents\...`), and blur the rest with `blur` lines. Do not move windows off the screen or maximize Revit to hide a title bar: the clip must look like pyRevit does for a user. Title bars of output windows and of the Section Box Preview show `<machine>\<user>`. Take the window rectangle from `win.ps1 -Op list` and blur `x|y|width|40` for as long as the window is visible (add a second blur line with the new rectangle for the time after it is moved). The blur radius comes from the region size (at most a quarter of the smaller side), so use regions at least 40 px high. Stills get the same blur: `ffmpeg -i in.png -filter_complex "[0]split[a][b];[b]crop=W:40:X:Y,boxblur=9:3[c];[a][c]overlay=X:Y" out.png`.

## 6. Traps

- Do not auto-answer native Yes/No dialogs with a watcher script: an agent's permission checks block it, and a half-answered dialog leaves Revit modal, so every MCP call returns `revit_busy`. Stub `forms.alert` in the run, capture the dialog as a still, or click it yourself while recording. Never leave a prompt pending.
- A synthetic Shift key (`keybd_event`) is not seen by WPF's key state, so Shift-click cannot be scripted. Start the same page from an agent run instead, or show the result only.
- Page handlers of an output page run through an ExternalEvent after the run that triggered them ends, so a run never sees the result of its own click. Look at the result in the next run.
- Placing in a view needs real mouse clicks. Revit ends a placement tool on Esc twice, not once, and a key press reaches the tool only after a canvas click gave it focus.
- A guide must show the build it documents: capture from a clone of the branch the page is for, and re-take a clip when the control it shows changes.

## 7. Before you commit

- [ ] Every still and contact sheet looked at, nothing private visible.
- [ ] Clips are 1920x1080 or a crop of it, 20 to 60 s, about 1 MB per 50 s, no audio track.
- [ ] Still, numbered list and clip use the same step numbers and the same button names as the build.
- [ ] Media sit in `docs/assets/tools/<tool>/`; no raw recordings, logs or steps files are committed.
- [ ] `mkdocs build --strict` passes.
- [ ] Sample-model edits are reverted and Revit is closed with **No** to Save.
