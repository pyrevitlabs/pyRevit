---
paths:
  - "pyrevitlib/pyrevit/agent/skills/**"
---

# Agent skill content

Rules for every line in a shipped skill. The reasoning and an example are in [Agent skill content](../../docs/contribute/agent-skills.md).

1. A line states something an agent would get wrong without it. Facts the agent can read from `lookup_pyrevit_api`, `get_context` or the error message are not repeated.
2. One owner per fact. A skill links to the skill that owns it by name and does not restate it.
3. A bullet is a rule plus at most one example. A second contract is its own bullet or is left out.
4. No edge-case qualifier unless an agent following the plain rule would produce a wrong result or a harmful side effect.
5. A review comment that only asks for a qualifier is answered with these rules and resolved without a change.
