# Extensions

The syntax of the commands on this page is in the command reference, under [`extend`](reference.md#extend) and [`extensions`](reference.md#extensions).

#### Finding Extensions

```powershell
$ pyrevit extensions search apex    # search for an extension with apex in name
$ pyrevit extensions info apex      # get info on extension with apex in name
```

- `<search_pattern>`: Regular Expression (REGEX) pattern to search for

#### Installing Extensions

```powershell
$ pyrevit extend pyApex --dest="C:\pyRevit\Extensions"     # install pyApex extension
```

- `--dest`: This is optional. If not provided, pyRevit attempts to install extension at the default third-party extension folder (usually `%appdata%/pyRevit/Extensions`). The destination directory will be added to pyRevit extensions search paths automatically and will be loaded on the next pyRevit reload.
- `--branch`: Optional. Branch or tag of the extension repo to install. Without it, the default branch of the repository is installed. An extension installed from a tag stays at that version: `pyrevit extensions update` can not update it, and `--all` skips it.

To install your own extensions, you’ll need to specify what type of extension you’re installing (ui or lib) and provide the url:

```powershell
$ pyrevit extend ui MyExtension "https://www.github.com/my-extension.git" --dest="C:\pyRevit\Extensions"
```

!!! warning ""

    **Preferred:** `--token=<token>` use a fine grained token with proper scope

!!! warning ""

    **Username and password:** `--username` and `--password` work with git hosts that accept an account password. GitHub accepts a token instead, so use `--token` there.

#### Managing Installed Extensions

List all installed extensions:

```powershell
$ pyrevit extensions

==> Installed Extensions
pyApex | Type: UIExtension | Repo: "https://github.com/apex-project/pyApex.git" | Installed: "C:\pyRevit\Extensions\pyApex.extension"
```

The commands below use the extension that has exactly the given name, ignoring case. If there is none, they accept a part of a name, so `apex` leads to `pyApex`. When several names contain it, `info` and `help` say so, and the other commands use the first one. Put a name that contains spaces in quotes.

Delete an extension completely using:

```powershell
$ pyrevit extensions delete pyApex
```

`delete` needs the full name and does not accept a part of it. When two installed extensions have the same name, it deletes neither and shows their folders. Deleting also removes the credential stored for the extension, if there is one. Its other settings stay in the config. When the extension is a link or junction to another folder, only the link is deleted.

Set origin url on an extension using:

```powershell
$ # changing origin remote url for `pyApex` extension
$ pyrevit extensions origin pyApex https://www.git.com/repo.git  

$ # resetting origin remote url back to default for `pyApex` extension
$ pyrevit extensions origin pyApex --reset
```

Add, remove extension search paths for all your existing extensions:

```powershell
$ pyrevit extensions paths add "C:\pyRevit\MyExtensions"    # add a search path
$ pyrevit extensions paths forget --all         # forget all search paths
```

Enable or Disable an extension in pyRevit config file:

```powershell
$ pyrevit extensions enable pyApex
$ pyrevit extensions disable pyRevitDevTools
$ pyrevit extensions enable master pyRevitDevTools
```

Without a clone name, the installed extensions are searched first, then the extensions shipped with the attached clones. Both are searched for the exact name before a part of a name counts. Name the clone for an extension shipped with a clone that is not attached.

Getting info, opening help or installed directory:

```powershell
$ pyrevit extensions info apex      # get info on extension with apex in name
$ pyrevit extensions help apex      # open help page
$ pyrevit extensions open apex      # open path in file explorer
```

`info` and `help` search the extension sources first and then the installed extensions, so they also answer for an installed extension that no source lists.

#### Updating Extensions

```powershell
$ pyrevit extensions update --all       # update all installed extension
$ pyrevit extensions update pyApex      # update pyApex extension
```

`--all` skips an extension that is not on a branch tracking a remote branch, such as a copied folder or a clone checked out at a tag, and continues after a failed update. A `.git` folder that is not a valid repository is a failure, not a skip. The exit code is `-1` when an update fails. A single named extension in that state is an error.

A shallow clone, made with `git clone --depth`, can't be updated or checked, and counts as a failure. Run `git fetch --unshallow` in its folder first.

For a private repository, pass `--token`, or `--username` and `--password`. Without them, the command uses the credential stored for the extension, which `pyrevit extend --persist-credentials` and the extension manager in Revit write. The stored credential is encrypted with Windows DPAPI, so only the Windows user who stored it can use it. When it cannot be decrypted, the update or check of that extension fails with a message that asks for `--token`.

A stored credential is only sent to the git host it was saved for. If the extension's origin points at another host, the command says so and goes on without the credential. A credential that was stored without its host is tied to the first host that accepts it, if the configuration file can be written. If you change the origin before that, it stays with the host of the old origin.

To see whether an extension is behind its repository without changing it, add `--check`:

```powershell
$ pyrevit extensions update pyApex --check
pyApex: 2 commits behind origin/main
```

`--check` fetches from the repository, so it downloads the new commits, but it does not change the installed files. The exit code is for scripts:

- `0`: there is no update.
- `1`: there is an update for at least one checked extension: it is behind, or its author removed commits from the branch (`1 commit removed from origin/main`).
- `-1`: a check failed, for example because the repository could not be reached or the credential was refused.

`pyrevit extensions update --all --check` checks every installed extension, and skips and continues the same way.

#### Managing Extensions Lookup Sources

`pyrevit` can lookup in other places when searching for extensions. This means that you can define a `json` file with all your private extensions and add the path to the `pyrevit` sources. Your extensions will show up in search results from then on and can be installed by their name:

```powershell
$ pyrevit extensions sources add "https://www.github.com/me/extensions.json"
```

- `<source_json_or_url>`: Can be a `json` file path or web url. `add` registers it, then reads it once and prints a warning when it cannot be reached or holds no extension list; the source stays registered.
