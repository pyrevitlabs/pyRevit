# Clones

#### Installing pyRevit

The syntax of the commands on this page is in the command reference, under [`clone`](reference.md#clone) and [`clones`](reference.md#clones).

`pyrevit` can maintain multiple clones of pyRevit on your system. In order to do so, it needs to assign a name to each clone (`<clone_name>`). You’ll set this name when cloning pyRevit or when adding an existing clone to `pyrevit` registry. From then on you can always refer to that clone by its name.

Let’s say I want one clone of pyRevit `master` branch as my master repo; one clone of pyRevit without the full git repository (much smaller download) as my main repo; and finally one clone of the `develop` branch of pyRevit as my development repo.

Let’s create the master clone first. This will be a full git repo of the master branch.

```powershell
# master is <clone_name> that we're providing to pyrevit cli
# we're not providing any value for <dest_path>, therefore pyrevit cli will clone
# pyRevit into the default path
$ pyrevit clone master
```

Now let’s create the main clone. This one does not include the full repository. It’ll be cloned from the ZIP archive provided by the Github repo:

```powershell
# we're providing the <dest_path> for this clone
# we're using the `base` deployment in this example which includes the base pyRevit tools
$ pyrevit clone main base --dest="C:\pyRevit\main"
```

- `<deployment_name>`: When provided the tool installs from the ZIP archive and NOT the complete git repo. This is the preferred method and is used with the native pyRevit installer. pyRevit has multiple deployments. These deployments are defined in the `pyRevitfile` inside the pyRevit repo, see [Deployments](../teams/deployments.md). Each deployment only deploys a subset of directories.

Now let’s create the final development clone. This is a full git repo.

```powershell
$ pyrevit clone dev --dest="C:\pyRevit\dev" --branch=develop
```

- `--branch=`: The branch or release tag to check out, such as `develop` or `v7.1.0.26319+1907`

A clone of a release tag stays at that version. A full git clone of a tag is on no branch, so `pyrevit clones update` can not update it. `--all` skips it, like every git clone on a branch that tracks no remote branch. A clone from a ZIP archive is installed again by an update, which replaces its folder.

#### Retrying an interrupted clone

When the git clone succeeds but the pre-built binaries for the branch are not available yet, `pyrevit clone` keeps the cloned folder and reports a warning without registering it. Running the same command again (same `<clone_name>`, `--dest` and `--source`) resumes: it installs the binaries into the kept folder and registers it, without deleting or resetting anything in it. When the kept folder already has files anywhere under `bin` (for example a local `dotnet run -- ci` build, even a partial one) or files in a leftover `bin.bak` or `bin.new` folder, the command installs nothing, because installing replaces `bin` and deletes the other two, and only registers the folder. Folders with no file in them, however deep, do not count.

Resuming only happens when the kept folder is an unregistered git clone with a complete checkout (a clone interrupted while checking out files is not resumed) whose `origin` is the requested source. The branch the kept folder has checked out must also be the branch being cloned (a folder checked out at a tag or commit, with a detached HEAD, is never resumed, so clones of a tag do not resume): the one given with `--branch`, or the default branch (`master`) when it is omitted. The checked-out branch must track a remote branch that still exists and the folder must not have local commits that are missing from it, and the clone name must not already be registered at another path as a clone that still opens, which includes a registration that only opens through a parent clone (a fresh clone, unlike a resume, replaces a registration of the same name). Remotes are compared ignoring credentials, scheme and a trailing `.git`, but the path case matters: `github.com/Org/Repo` and `github.com/org/repo` are different sources, and the error names both. A folder created from a `--image` archive is never resumed. If the existing folder does not qualify, the command stops with an error that names the reason and what to do:

- Not a git repository or not a valid pyRevit clone, no `origin`, another `origin`, or an incomplete checkout (no index, or tracked files missing from disk, which includes a tracked file you deleted by hand): move the folder aside, or delete it if it holds nothing you need, or choose another `--dest`. Do not register or update it.
- Local commits, or another branch that tracks a remote branch: commit or stash your work first, then register the folder, or choose another `--dest`:

```powershell
$ pyrevit clones add <clone_name> "<path_to_kept_folder>"
```

  `clones add` only registers the folder and changes nothing in it. `clones update <clone_name>` discards uncommitted edits to tracked files and merges the remote branch into your local commits; add `--skip-bin` to keep the folder's `bin`.

- A branch that tracks no remote branch, or a detached HEAD, such as a clone of a release tag that has no binaries: delete the folder if it holds nothing you need, or choose another `--dest`. To keep it, register it with `clones add` and [build the binaries](../dev-guide.md) there if they are missing. `clones update` refuses it.
- The folder is already registered as a clone that still opens: refresh it with `pyrevit clones update <clone_name>`, or choose another `--dest`. A git clone of a release tag can't be refreshed: choose another `--dest`, or delete the clone with `pyrevit clones delete <clone_name>`. That deletes its folder without asking, so save the work you need first.
- The folder is registered but no longer a valid clone: move it aside, or delete it if it holds nothing you need, which drops its stale registration, or choose another `--dest`.
- The clone name is registered at another path: choose another name or `--dest`, or run `pyrevit clones forget <clone_name>` first. A registration that `pyrevit clones info` cannot find, because it only opens through its parent clone, cannot be forgotten by name: choose another name, or replace it with `pyrevit clones add "<clone_name>" "<path_to_kept_folder>" --force`.

#### Installing Custom Clones

You can also use the clone command to install your own pyRevit clones from any git url. Provide `--source=<repo_url>` to clone from a git repo, or `--image=<archive_url>` to install from a ZIP archive. If you are cloning from a private repository, you can provide the `--username` and `--password` to the repo account as well.

```powershell
$ pyrevit clone mypyrevit --source="https://www.github.com/my-pyrevit.git" --dest="C:\pyRevit\mypyrevit" --branch=develop
```

Or install from a ZIP archive with `--image`:

```powershell
$ pyrevit clone mypyrevit --image="\\network\my-pyrevit.ZIP" --dest="C:\pyRevit\mypyrevit"
```

#### Maintaining Clones

You can see a list of registered clones using. Notice the full clones and the no-git clones are listed separately:

```powershell
$ pyrevit clones

==> Registered Clones (full git repos)
dev | Branch: "develop" | Version: "7.2.0.26332+1140" | Path: "C:\pyRevit\dev"
==> Registered Clones (deployed from archive/image)
main | Deploy: "base" | Branch: "master" | Version: "7.1.0.26319+1907" | Path: "C:\pyRevit\main"
```

Get info on a clone or open the path in file explorer:

```powershell
$ pyrevit clones info master        # get info on master clone
$ pyrevit clones open dev           # open dev in file explorer
```

Get info on available engines and deployments in a clone:

```powershell
$ pyrevit clones deployments dev    # print a list of deployments
$ pyrevit clones engines dev        # print a list of engines
```

Add existing clones (created without using `pyrevit`), remove, rename, and delete clones:

```powershell
$ pyrevit clones add newclone "C:\Some\Path"     # register existing clone

$ pyrevit clones forget newclone     # forget a clone (does not delete)
$ pyrevit clones forget --all        # forget all clones

$ pyrevit clones rename main base   # rename clone `main` to `base`

$ pyrevit clones delete base        # delete clone `base`
$ pyrevit clones delete --all       # delete all clones
$ pyrevit clones delete --all --clearconfigs    # delete all clones and the whole user configuration file
```

Deleting a clone removes the links and junctions in its folder and keeps the folders they point to. If the clone folder is itself a link, only the link is removed.

`--clearconfigs` deletes the active `pyRevit_config.ini`, including settings unrelated to the clones, so it only applies together with `--all`. With an all-users install, an elevated terminal deletes the machine-wide file in `%PROGRAMDATA%\pyRevit` and a standard terminal deletes the user's file in `%APPDATA%\pyRevit`; see the [configuration file](../teams/configuration-file.md). A machine-wide file with the Windows read-only attribute is the active file for every terminal and cannot be deleted. Unregistering the first clone already has to save that file, so the command fails there, stops and removes nothing. Deleting a single clone always keeps the configuration and only removes that clone's registration; `--clearconfigs` is ignored there with a warning on stderr.

#### Managing Git Clones

Get info about branch, version and current head commit:

```powershell
$ pyrevit clones branch dev     # get current branch of `dev` clone
$ pyrevit clones version dev    # get current version of `dev` clone
$ pyrevit clones commit dev     # get current head commit of `dev` clone
$ pyrevit clones origin dev     # get origin url for `dev` clone
```

Setting current branch:

```powershell
$ pyrevit clones branch dev master  # changing current branch to master for `dev` clone
```

Setting current version. This moves the checked-out branch to the commit of a release tag, even one that is only on another branch, such as a `master` release tag in a `develop` clone:

```powershell
$ pyrevit clones version dev v7.1.0.26319+1907  # changing current version of the `dev` clone to a release tag
```

Setting current head commit. The commit can be anywhere in the clone, also on another branch; a branch or tag name works too:

```powershell
$ pyrevit clones commit dev 9f189e297  # changing current commit for `dev` clone
```

Setting origin remote url:

```powershell
$ # changing origin remote url for `dev` clone
$ pyrevit clones origin dev https://www.git.com/repo.git  

$ # resetting origin remote url back to default for `dev` clone
$ pyrevit clones origin dev --reset
```

#### Updating Clones

The update command automatically updates full git clones using git pull and no-git clones by downloading and replacing all contents:

```powershell
$ pyrevit clones update --all       # update all clones
$ pyrevit clones update dev         # update `dev` clone only
```

Updating a git clone discards uncommitted edits to its tracked files. The edits are kept when the update can't reach the remote, the remote no longer has the branch, or your commits conflict with the remote's. In that last case, merge them with git or install the clone again. When the remote branch was rewritten, as by a force push, the clone moves to the rewritten branch, unless it has commits that were never on the remote branch.

A shallow clone, made with `git clone --depth`, can't be updated. Run `git fetch --unshallow` in its folder first.

`--all` continues after a failed update. The exit code is then `-1`.
