# Agent skill content

The skills under `pyrevitlib/pyrevit/agent/skills` are read by an agent whenever it works on a Revit task, and every line competes with the task for the agent's context. This page owns the rules for what a skill line may contain. The folder layout, front matter and size limits of a skill are in [Skills](../agents/skills.md).

## Rules

1. **A line states something an agent would get wrong without it.** Facts the agent can read from `lookup_pyrevit_api`, `get_context` or the error message are not repeated.
2. **One owner per fact.** A skill links to the skill that owns the fact by name and does not restate it.
3. **A bullet is a rule plus at most one example.** A second contract, such as an exception or an edge case, is its own bullet or is left out.
4. **No edge-case qualifier** unless an agent that follows the plain rule would produce a wrong result or a harmful side effect.
5. **A review comment that only asks for a qualifier** is answered with these rules and resolved without a change.

An illustrative bullet that breaks rules 3 and 4, because each added sentence is true but covers a case an agent meets rarely or can read from the error message:

> Open a transaction with `revit.Transaction("name")` before any change. A transaction that is not committed is rolled back when the context exits, which also happens if a nested call raises, unless a failure handler has already turned the rollback into a commit. Changes in two documents need one transaction in each, opened in the order the documents were loaded.

The same bullet after the rules:

> Open a transaction with `revit.Transaction("name")` before any change. For example `with revit.Transaction("Rename sheets"): sheet.Name = "A-101"`.

## Why

The mechanical limits of the build measure size: a skill body over 500 lines fails, and a skill over about 5,000 tokens is reported. They do not measure density, and a skill far below them still gets harder to use when each correct edge case adds a sentence.

[Anthropic's skill authoring best practices](https://platform.claude.com/docs/en/agents-and-tools/agent-skills/best-practices) and the [agentskills.io best practices](https://agentskills.io/skill-creation/best-practices.md) give the same guidance:

- Add what the agent would get wrong without it, and cut the rest.
- Keep the detail moderate. An edge case is better left to the agent's own judgment when most agents handle it correctly.
- Give a default, not a menu of options.

An accurate line is not enough reason to add it. A line that is accurate and not needed still costs context on every task that loads the skill.

## Where the rules are read

- This page is the owner. The reasoning and the examples live here once.
- [`.claude/rules/agent-skills.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.claude/rules/agent-skills.md) holds the five rules and links here. It is scoped to the skills folder by its `paths` front matter, so Claude Code and CodeRabbit load it only when a skill file is involved.
- [`AGENTS.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/AGENTS.md) carries a two-line pointer for tools that read only that file.
