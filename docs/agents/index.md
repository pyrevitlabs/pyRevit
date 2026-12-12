# Agents (MCP)

!!! warning "Status: experimental"

    The agent runtime is experimental and off by default. Enable it with
    `pyrevit configs agent enable` (see [Getting started](get-started.md)). The setting is stored in the
    clone's own config when it has one, otherwise in the shared user config. A clone without its own config
    therefore shares the setting with every other clone that reads the user config.

The agent runtime lets any MCP-capable coding agent (Claude Code, Codex, Cursor, VS Code,
OpenCode, ...) read and change a live Revit model by sending **Python programs**, not by calling
hundreds of per-API tools. The Revit API is the toolset; MCP is only the control
protocol. The human stays in control: by default, the model changes a run makes are approved inside Revit.

!!! warning "Model data leaves the machine and is recorded locally"

    Whatever the agent reads (element names, parameter values, results) is sent to
    the agent's model provider. Check this against your project's confidentiality rules
    before enabling the agent runtime. The runtime also stores each run's script, request,
    response, large result, captured images and exported files in plaintext under
    `%APPDATA%\pyRevit\agent` for at least 14 days; see [Run records](records.md#run-records).

## Where to start

| You want to | Read |
|---|---|
| Let an agent work in your model | [Get started](get-started.md), then [Sessions and the agent panel](sessions.md) and [Approval and policy](approval.md) |
| Restrict agents for a team or a machine | [Admin lock](../teams/agent-admin-lock.md) and [Configuration](configuration.md) |
| Connect an MCP client or write an agent | [MCP tools](tools.md), [Scripts for agents](scripts.md) and [Skills](skills.md) |
| Review what an agent did, or report a bug with a recording | [Run records and the recorder](records.md) |
| Use the command line instead of MCP | [CLI workflows](cli.md) |
| Fix a connection that fails | [Troubleshooting](troubleshooting.md) |
| Change the agent runtime itself | [Agent runtime design](../agent-runtime.md) |
