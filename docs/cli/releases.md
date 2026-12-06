# Releases

The syntax of the commands on this page is in the command reference, under [`releases`](reference.md#releases).

You can get information, and download the archive or installer for pyRevit releases using the cli tool. Releases are listed newest version first:

```powershell
$ pyrevit releases
==> Releases
pyRevit v7.1.0 | Tag: v7.1.0.26319+1907 | Version: 7.1.0.26319 | Url: "https://github.com/pyrevitlabs/pyRevit/releases/tag/v7.1.0.26319%2B1907"
pyRevit v7.0.1 | Tag: v7.0.1.26312+1155 | Version: 7.0.1.26312 | Url: "https://github.com/pyrevitlabs/pyRevit/releases/tag/v7.0.1.26312%2B1155"
pyRevit v7.0.0 | Tag: v7.0.0.26278+2233 | Version: 7.0.0.26278 | Url: "https://github.com/pyrevitlabs/pyRevit/releases/tag/v7.0.0.26278%2B2233"
...
```

`latest` prints the newest release. A search pattern, such as a version, prints every matching release, and `open` and `download` use the first (newest) match. Add `--notes` to print the release notes under the release, and `--pre` to include pre-releases:

```powershell
$ pyrevit releases 7.1 --notes
==> Releases
pyRevit v7.1.0 | Tag: v7.1.0.26319+1907 | Version: 7.1.0.26319 | Url: "https://github.com/pyrevitlabs/pyRevit/releases/tag/v7.1.0.26319%2B1907"
	**pyRevit 7.1 is a hardening release.** ...
```

```powershell
# opens the latest release web page
$ pyrevit releases open latest
```

```powershell
# download the installer
$ pyrevit releases download installer 7.1.0 --dest="$env:USERPROFILE\Downloads"
Downloaded package to "C:\Users\<user>\Downloads\pyRevit_7.1.0.26319_signed.exe"

# or the archive
$ pyrevit releases download archive 7.1.0 --dest="$env:USERPROFILE\Downloads"
Downloaded package to "C:\Users\<user>\Downloads\v7.1.0.26319+1907.zip"
```

Add `--admin` to download the installer that installs pyRevit for all users.
