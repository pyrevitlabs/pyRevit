# Documentation and tutorials

This site is built from the `docs/` folder of the pyRevit repository with MkDocs. The Python API reference is generated from the docstrings in `pyrevitlib/pyrevit`.

To improve a page, edit its Markdown file and open a pull request against `develop`. Build the site before you push:

```bash
mkdocs build --strict
```

Tutorials are welcome, both written guides for the [Tools](../tools/index.md) pages and videos. Share them on the [pyRevit forum](https://discourse.pyrevitlabs.io), or add them to the relevant page with a pull request.

See [Contributing](../CONTRIBUTING.md) for the workflow.

## Where a change is published

The site has a version for each minor release and one for `develop`, and the version selector switches between them (see [Versioned docs](../ci-cd.md#versioned-docs)).

- A pull request into `develop` changes the `develop` version.
- A fix that readers of the current release need also goes into the `docs` branch, through a pull request with `docs` as its base. That branch publishes the release named in its `pyrevitlib/pyrevit/version`, so describe only what that release does. A page copied from `develop` can describe changes the release does not have.

## Documentation rules

These rules apply to the pages under `docs/` and to the root Markdown files the site publishes. In them, the build of a page is the pyRevit of the version the page is published in. [Release qualification](../release-qualification.md#documentation-and-links) checks the pages once per release.

1. **As-is.** A page describes what its build does. It has no history, plans or proposals, so no "no longer", "used to", "now", "new" or "currently". The words are fine in their ordinary sense, as in "a new view". The version selector says which release a reader is on, so a page does not say which pyRevit version introduced a feature. A removed feature is mentioned only where a reader of an old script or config would hit it, and then in one admonition. See [Google: timeless documentation](https://developers.google.com/style/timeless-documentation).
2. **One location per fact.** Each fact, such as the supported Revit years, engine versions, CLI usage, config keys, paths and defaults, has one owner: a page or a source file. Other pages link to it. Prefer generating from the source, as `docs/gen_source_pages.py` does for the CLI command reference, engines, deployments, executor result codes and the MCP tool reference. A new table that copies a value from code needs a reason for not being generated.
3. **CLI.** `UsagePatterns.txt` owns the commands, their flags and their order, and the generated [command reference](../cli/reference.md) shows them. The pages under `docs/cli/` show workflows and sample output. They link to the command reference instead of repeating the usage syntax, and do not list every flag, but may explain a flag that a workflow needs, in step with its `--help` text. A change to `UsagePatterns.txt` also changes the `--help` pages in `PyRevitCLIAppHelps.cs`, the autocomplete source that the `ci` build regenerates, and the pages that show the command. Sample output comes from a run of the build.
4. **Supported versions only.** A page names only the [Revit years](../adding-revit-version.md#revit-versions-and-net) and [engines](../runtime/engines.md) its build supports. A sample, screenshot or table with an unsupported version is replaced. The exception is a page about a file format that still exists, such as the [Revit file internals](../revit-files/index.md) pages. The page, or the index of its section, then says that the samples can be older.
5. **Product text matches the page.** Tool names, button labels, window titles and screenshots match the build. Button titles and tooltips come from bundle metadata, so a page names a button and does not quote its tooltip.
6. **Screenshots and clips.** A screenshot is taken from the build and cropped to the window or section, with no user name, home path, server address or token. A page that keeps an older screenshot says so, and names the release it shows when that is known. Clips follow [Tutorial clips](#tutorial-clips).
7. **Same change as the code.** A pull request that changes behaviour, a flag, a label or a default updates the pages that describe it, as `AGENTS.md` requires for docstrings.
8. **Moved content is not verified content.** Content moved from another place, such as Notion, a wiki or the forum, is checked against the code before it is merged.
9. **Conditional paths are checked live.** A claim read from code is checked in a running build when the code has an unfinished or conditional path, for example a button with an incomplete handler or a file chosen by Revit year.
10. **Relative links between pages.** A `https://docs.pyrevitlabs.io/...` link leads to `/latest/`, which takes readers out of the version they are reading. `README.md` is the exception, because GitHub renders it too.

## Tutorial clips

A tool guide that explains a procedure has an annotated screenshot, the same steps as a numbered list, and a short clip, in that order. The Keynotes page shows the pattern in [Placing Keynotes](../tools/keynotes.md#placing-keynotes).

- **Annotated screenshot.** A red box with a number on each control the steps use, and a legend strip below the picture with one numbered line per step. The numbers match the numbered list in the page text.
- **Clip.** Recorded on a 1920x1080 stage with Revit not maximized, 20 to 60 seconds, about 1 MB per 50 seconds, H.264 without audio. Each step has a caption of a few words and a red box around the control that is pressed next.
- **Files.** Under `docs/assets/tools/<tool>/`, embedded with a `<video controls muted playsinline preload="metadata" width="100%">` block as on the [Overkill](../tools/overkill.md) page, followed by one sentence that says what the clip shows.
- **Content.** Only the Autodesk sample models or synthetic content. A title bar, status bar or list that shows a user name, machine name, home path or server address is blurred. Windows stay where and as large as pyRevit opens them, so the clip looks like pyRevit does for a user.

The `record-tutorial-media` skill in [`.github/skills`](https://github.com/pyrevitlabs/pyRevit/tree/develop/.github/skills/record-tutorial-media) has the scripts and the procedure that produce these files.
