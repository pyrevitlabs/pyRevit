# Configure

Use the `config` command to configure pyRevit on your machine from an existing template configuration file:

```powershell
$ pyrevit config --from="C:\myPyRevitTemplateConfig.ini"
```

The `configs` command reads and changes single options. The syntax of both commands is in the command reference, under [`config`](reference.md#config) and [`configs`](reference.md#configs), and `pyrevit configs --help` lists the options and the groups `routes`, `agent`, `telemetry` and `apptelemetry`. Run `pyrevit configs <group> --help`, for example `pyrevit configs agent --help`, for the options of a group.

#### Configuring Sensitive Tools

You can enable or disable a few tools in pyRevit configurations:

```powershell
$ pyrevit configs usercanupdate no
$ pyrevit configs usercanextend no
$ pyrevit configs usercanconfig no
```

- `usercanupdate`: Enable/Disable the Update button in pyRevit
- `usercanextend`: Enable/Disable the Extensions button in pyRevit
- `usercanconfig`: Enable/Disable the Settings button in pyRevit

#### Configuring Your Own Options

Use the `configs` command to configure your custom config options. Specify the option in `section:option` format:

```powershell
$ pyrevit configs mysection:myswitch enable      # set myswitch to True
$ pyrevit configs mysection:myvalue 12           # set myvalue to 12
```

#### Using Config as Seed

Seed the configuration to `%PROGRAMDATA%/pyRevit` to be used as basis for pyRevit configurations when configuring pyRevit using System account on a user machine

```powershell
$ pyrevit configs seed
```

- `--lock`: Sets the read-only attribute on the seeded file, which locks the configuration for every user of the machine. See [Configuration file](../teams/configuration-file.md).

#### Resetting Settings

Return settings to their defaults without touching the installation. Reset removes the stored values, so every setting falls back to the default declared in pyRevit itself.

```powershell
$ pyrevit configs reset --dryrun
$ pyrevit configs reset core
```

- `<section>`: Resets only that section of the config file, for example `core`, `routes` or `telemetry`. For these, only the settings pyRevit defines are removed; bookkeeping such as the config version stays. The registered user extension folders (`core:userextensions`) are also kept, so a reset never unregisters them; use `pyrevit extensions paths forget` for that. Any other section, such as an extension's, is removed whole. A section name that pyRevit does not define and the config file does not contain is rejected as a typo. Without a section, every section is reset except `environment`, which holds the registered clones and extension sources and is never reset. After a full reset that removed something, shipped extensions that are off by default are switched off again, provided a shipped extensions folder is found. A reset of a single section does not do this.
- `--dryrun`: Lists what would be reset and changes nothing.

Before changing anything, `reset` copies the config file to `pyRevit_config.reset.<timestamp>.ini` in your Documents folder (next to the config file when there is no Documents folder). A read-only config file is refused. If a seeded config exists in `%PROGRAMDATA%/pyRevit`, it is only copied when the user config is first created, so a reset does not bring it back.
