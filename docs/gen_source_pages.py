"""Generate reference pages whose content is owned by source files.

The CLI command reference, the engine table, the deployment table, the
script result codes and the MCP tool reference are read from the files the
product itself uses, so the published pages cannot drift from the code.
"""

import json
import re
import tomllib
from collections import Counter, OrderedDict
from pathlib import Path

import mkdocs_gen_files


CLI_USAGE = Path("dev/pyRevitLabs/pyRevitCLI/Resources/UsagePatterns.txt")
PYREVITFILE = Path("pyRevitfile")
SCRIPT_EXECUTOR = Path("dev/pyRevitLabs.PyRevit.Runtime/ScriptExecutor.cs")
MCP_TOOL_LIST = Path(
    "dev/pyRevitLabs/tests/pyRevitCLI.Tests/Goldens/mcp-legacy-2025-06-18.jsonl"
)
MCP_COMMON_ARGUMENTS = ("title", "reason", "revit")

RESULT_CODE = re.compile(r"public static int (\w+) = (\d+);")
CAMEL_BOUNDARY = re.compile(r"(?<=[a-z])(?=[A-Z])")
CODE_SPAN = re.compile(r"(`[^`]*`)")


def cli_commands():
    """Group the CLI usage patterns by their first command word.

    Returns:
        OrderedDict: command name mapped to its usage lines, in file order.
            Patterns without a command word (``--help``, ``--version``) are
            grouped under ``pyrevit``.
    """
    groups = OrderedDict()
    for line in CLI_USAGE.read_text(encoding="utf-8").splitlines():
        usage = line.strip()
        if not usage.startswith("pyrevit"):
            continue
        words = usage.split()
        command = words[1] if len(words) > 1 else ""
        if not re.fullmatch(r"[a-z]+", command):
            command = "pyrevit"
        groups.setdefault(command, []).append(usage)
    return groups


def write_cli_reference():
    """Write ``cli/reference.md`` with one section per CLI command."""
    with mkdocs_gen_files.open("cli/reference.md", "w") as page:
        print("# Command reference\n", file=page)
        print(
            "Every usage pattern the `pyrevit` command line accepts, generated "
            f"from `{CLI_USAGE.as_posix()}`.\n",
            file=page,
        )
        for command, usages in cli_commands().items():
            title = "General" if command == "pyrevit" else f"`{command}`"
            print(f"## {title}\n", file=page)
            print("```text", file=page)
            print("\n".join(usages), file=page)
            print("```\n", file=page)
    mkdocs_gen_files.set_edit_path("cli/reference.md", Path("../") / CLI_USAGE)


def write_engines():
    """Write ``runtime/engines.md`` from the engines in ``pyRevitfile``.

    Only engines marked ``runtime = true`` can load pyRevit, so the page
    separates the ids ``pyrevit attach`` accepts from the script-only engines.
    """
    engines = tomllib.loads(PYREVITFILE.read_text(encoding="utf-8"))["engines"]
    with mkdocs_gen_files.open("runtime/engines.md", "w") as page:
        print("# Engines\n", file=page)
        print(
            "Script engines shipped with pyRevit, generated from `pyRevitfile`.\n",
            file=page,
        )
        print(
            "A runtime engine loads pyRevit itself: `pyrevit attach` accepts its "
            "engine id, and `default` selects the `DEFAULT` engine. A script "
            "engine only runs scripts that ask for it and cannot be attached.\n",
            file=page,
        )
        print("| Name | Engine id | Kernel | Use | Folder | Description |", file=page)
        print("|---|---|---|---|---|---|", file=page)
        for name, engine in engines.items():
            use = "Runtime, attachable" if engine.get("runtime") else "Scripts only"
            print(
                "| `{}` | `{}` | {} | {} | `{}` | {} |".format(
                    name,
                    engine["version"],
                    engine["kernel"],
                    use,
                    engine["path"],
                    engine.get("description", ""),
                ),
                file=page,
            )
    mkdocs_gen_files.set_edit_path("runtime/engines.md", Path("../") / PYREVITFILE)


def write_deployments():
    """Write ``teams/deployments.md`` from the deployments in ``pyRevitfile``."""
    deployments = tomllib.loads(PYREVITFILE.read_text(encoding="utf-8"))["deployments"]
    with mkdocs_gen_files.open("teams/deployments.md", "w") as page:
        print("# Deployments\n", file=page)
        print(
            "A deployment is a named subset of the pyRevit files. Pass its name "
            "to `pyrevit clone <clone_name> <deployment_name>` to install only "
            "those paths. Generated from `pyRevitfile`.\n",
            file=page,
        )
        for name, paths in deployments.items():
            print(f"## `{name}`\n", file=page)
            print("```text", file=page)
            print("\n".join(paths), file=page)
            print("```\n", file=page)
    mkdocs_gen_files.set_edit_path("teams/deployments.md", Path("../") / PYREVITFILE)


def write_result_codes():
    """Write ``runtime/executor-result-codes.md`` from the C# result codes."""
    codes = RESULT_CODE.findall(SCRIPT_EXECUTOR.read_text(encoding="utf-8"))
    with mkdocs_gen_files.open("runtime/executor-result-codes.md", "w") as page:
        print("# Executor result codes\n", file=page)
        print(
            "Codes the script executor returns after running a command, "
            f"generated from `{SCRIPT_EXECUTOR.as_posix()}`.\n",
            file=page,
        )
        print("| Code | Result |", file=page)
        print("|---|---|", file=page)
        for name, code in sorted(codes, key=lambda item: int(item[1])):
            print(f"| {code} | {CAMEL_BOUNDARY.sub(' ', name)} |", file=page)
    mkdocs_gen_files.set_edit_path(
        "runtime/executor-result-codes.md", Path("../") / SCRIPT_EXECUTOR
    )


def mcp_tools():
    """Read the MCP tool list from the golden ``tools/list`` answer.

    The golden file is what ``McpLegacyGoldenTests`` compares the server's
    answer against, so it matches the tool schemas the server reports.

    Returns:
        list: the tool definitions (name, description, inputSchema,
            annotations) in the order the server lists them.
    """
    for line in MCP_TOOL_LIST.read_text(encoding="utf-8").splitlines():
        result = json.loads(line).get("result", {})
        if "tools" in result:
            return result["tools"]
    raise ValueError(f"no tools/list answer in {MCP_TOOL_LIST}")


def markdown_text(text):
    """Escape the characters of a tool description that Markdown would read as HTML.

    Args:
        text (str): description text, with code spans in backticks.

    Returns:
        str: the text with ``<`` and ``>`` escaped outside code spans.
    """
    parts = CODE_SPAN.split(text.replace("\n", " "))
    return "".join(
        part
        if part.startswith("`")
        else part.replace("<", "&lt;").replace(">", "&gt;").replace("|", "\\|")
        for part in parts
    )


def mcp_type(schema):
    """Describe the JSON type of a tool argument, with its enum values and bounds.

    Args:
        schema (dict): the JSON schema of one argument.

    Returns:
        str: a Markdown phrase such as ``integer, 320 to 2400``.
    """
    types = schema.get("type", "any")
    kind = " or ".join(types) if isinstance(types, list) else types
    if kind == "array" and "items" in schema:
        kind = f"array of {mcp_type(schema['items'])}"
    details = []
    if "enum" in schema:
        details.append("one of " + ", ".join(f"`{value}`" for value in schema["enum"]))
    low, high = schema.get("minimum"), schema.get("maximum")
    if low is not None and high is not None:
        details.append(f"{low:g} to {high:g}")
    elif low is not None:
        details.append(f"at least {low:g}")
    elif high is not None:
        details.append(f"at most {high:g}")
    if "minItems" in schema and schema.get("minItems") == schema.get("maxItems"):
        details.append(f"{schema['minItems']} items")
    if "maxLength" in schema:
        details.append(f"at most {schema['maxLength']} characters")
    return ", ".join([kind, *details])


def mcp_argument_rows(properties, required, prefix=""):
    """Flatten a tool's argument schema into table rows.

    Args:
        properties (dict): the ``properties`` of a JSON schema object.
        required (list): names of the required arguments of that object.
        prefix (str): dotted path of the enclosing object argument.

    Returns:
        list: ``(name, type, required, description)`` tuples, nested object
            arguments following their parent with a dotted name.
    """
    rows = []
    for name, schema in properties.items():
        rows.append(
            (
                prefix + name,
                mcp_type(schema),
                "yes" if name in required else "no",
                schema.get("description", ""),
            )
        )
        if "properties" in schema:
            rows.extend(
                mcp_argument_rows(
                    schema["properties"], schema.get("required", []), f"{prefix}{name}."
                )
            )
    return rows


def mcp_hints(annotations):
    """Summarize a tool's MCP annotations in words.

    Args:
        annotations (dict): the ``annotations`` of a tool definition.

    Returns:
        str: ``read-only``, or ``not read-only`` with ``destructive`` and
            ``open-world`` when the hints are set.
    """
    hints = ["read-only" if annotations["readOnlyHint"] else "not read-only"]
    if annotations["destructiveHint"]:
        hints.append("destructive")
    if annotations["openWorldHint"]:
        hints.append("open-world")
    return ", ".join(hints)


def write_mcp_tool_reference():
    """Write ``agents/tool-reference.md`` with one section per MCP tool.

    Arguments that most tools share (``title``, ``reason``, ``revit``) are
    described once under "Common arguments" and only named in each tool's
    section.
    """
    tools = mcp_tools()
    common = {}
    for name in MCP_COMMON_ARGUMENTS:
        variants = Counter(
            json.dumps(tool["inputSchema"]["properties"][name], sort_keys=True)
            for tool in tools
            if name in tool["inputSchema"]["properties"]
        )
        common[name] = json.loads(variants.most_common(1)[0][0])
    with mkdocs_gen_files.open("agents/tool-reference.md", "w") as page:
        print("# MCP tool reference\n", file=page)
        print(
            "This page is for people who connect an MCP client or write an agent. "
            "It lists every tool of the `pyrevit mcp` server with its arguments, "
            "generated from the tool list the server reports "
            f"(`{MCP_TOOL_LIST.as_posix()}`). Behaviour the schemas do not say is "
            "on [MCP tools](tools.md).\n",
            file=page,
        )
        print("| Tool | MCP hints |", file=page)
        print("|---|---|", file=page)
        for tool in tools:
            print(
                f"| [`{tool['name']}`](#{tool['name']}) "
                f"| {mcp_hints(tool['annotations'])} |",
                file=page,
            )
        print("\n## Common arguments\n", file=page)
        print("| Argument | Type | Description |", file=page)
        print("|---|---|---|", file=page)
        for name, schema in common.items():
            description = markdown_text(schema["description"])
            print(f"| `{name}` | {mcp_type(schema)} | {description} |", file=page)
        for tool in tools:
            schema = tool["inputSchema"]
            print(f"\n## {tool['name']}\n", file=page)
            print(markdown_text(tool["description"]) + "\n", file=page)
            own = {
                name: value
                for name, value in schema["properties"].items()
                if name not in common or value != common[name]
            }
            shared = [
                f"`{name}`" + (" (required)" if name in schema["required"] else "")
                for name in common
                if name in schema["properties"] and name not in own
            ]
            if own:
                print("| Argument | Type | Required | Description |", file=page)
                print("|---|---|---|---|", file=page)
                for name, kind, required, description in mcp_argument_rows(
                    own, schema["required"]
                ):
                    print(
                        f"| `{name}` | {kind} | {required} "
                        f"| {markdown_text(description)} |",
                        file=page,
                    )
                print("", file=page)
            if shared:
                print("Common arguments: " + ", ".join(shared) + ".", file=page)
    mkdocs_gen_files.set_edit_path(
        "agents/tool-reference.md", Path("../") / MCP_TOOL_LIST
    )


write_cli_reference()
write_engines()
write_deployments()
write_result_codes()
write_mcp_tool_reference()
