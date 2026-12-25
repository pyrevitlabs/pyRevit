r"""Compare the `[PERF]` timings of pyRevit runtime logs without importing Revit.

A runtime log is `%APPDATA%\pyRevit\<year>\pyRevit_<year>_<pid>_runtime.log`
and holds `[PERF]` lines only with `[core] filelogging = true`. The tool takes
the last session of each log, reduces several logs of one side to the median
per phase, and prints the phases of side A (the baseline) against side B (the
candidate) with the percent delta.

The line formats come from `SessionManagerService.cs`, `UIManagerService.cs`
and `SmartButtonScriptInitializer.cs` in `dev/pyRevitLoader`, the reload line
from `pyrevitlib/pyrevit/loader/sessionmgr.py`, and the agent warm-up line from
`AgentHost.cs`. A change to one of those emitters needs the matching change to
the patterns here.

Example:
    python dev/scripts/compare_perf_logs.py --a prev1.log prev2.log --b cand1.log cand2.log
"""

from __future__ import annotations

import argparse
import json
import re
import statistics
import sys
from typing import NamedTuple

ENTRY = re.compile(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d{3} \w+ \[[^\]]*\] (.*)$")
SESSION_LOADED = re.compile(r"^Session loaded in (\d+)ms$")
RELOAD_START = re.compile(r"^Loading session using C# LoadSession method\.\.\.")
STEP = re.compile(r"^\[PERF\] (\S.*?): (\d+)ms(?: \((.*)\))?$")
CHILD = re.compile(r"^\[PERF\]   (.+?): (\d+)ms$")
BUILD_LOAD = re.compile(r"^\[PERF\] (.+?) - Build: (\d+)ms, Load: (\d+)ms$")
STARTUP_SCRIPT = re.compile(r"^(.+) - StartupScript$")
BUILD_UI = re.compile(r"^(.+) - BuildUI$")
SMART_BUTTON = re.compile(r"^(.+?)/SmartButton '(.+)'$")
PARSE = re.compile(r"^parse '(.+)'$")
FAILED_WARM_UP = "Agent warm-up failed"
PRELOAD_PART = re.compile(r"(new engine|cached engine|execute) (\d+)ms")
WARM_UP = re.compile(r"^\[PERF\] agent engine warm-up: exit code (-?\d+) in (\d+) ms")


class Row(NamedTuple):
    """One phase compared across both sides.

    Attributes:
        phase: Phase name such as `Preload` or `BuildUI/pyRevitCore`.
        a: Median milliseconds of side A, or None when A has no such phase.
        b: Median milliseconds of side B, or None when B has no such phase.
        delta_pct: B against A in percent, or None when a side is missing or A is zero.
        a_samples: Number of logs of side A that have the phase, or None when unknown.
        b_samples: Number of logs of side B that have the phase, or None when unknown.
    """

    phase: str
    a: float | None
    b: float | None
    delta_pct: float | None
    a_samples: int | None = None
    b_samples: int | None = None


def read_messages(path):
    """Return the message of every well-formed log entry of a file, in order.

    Lines that do not start with a timestamp, a level and a logger tag, such as
    the continuation lines of a multi-line message, are ignored.
    """
    with open(path, encoding="utf-8", errors="replace") as handle:
        matches = (ENTRY.match(line.rstrip("\r\n")) for line in handle)
        return [match.group(1) for match in matches if match]


def last_session(messages):
    """Split off the last session that ended with a `Session loaded` line.

    A session starts after the previous `Session loaded` line. A reload logs
    `Loading session using C# LoadSession method...` before its load, so the
    session starts after the last such line. A load that Postload replaced by a
    nested reload writes `Postload triggered a nested reload` only after the
    nested load has finished and logged its own `Session loaded` line, so that
    marker belongs to no session.

    Returns:
        A tuple of the session's messages up to and including its summary line,
        and the messages that follow it. The first is empty when no session
        ended in the log.
    """
    ends = [i for i, message in enumerate(messages) if SESSION_LOADED.match(message)]
    if not ends:
        return [], []
    end = ends[-1]
    start = ends[-2] + 1 if len(ends) > 1 else 0
    for i in range(start, end):
        if RELOAD_START.match(messages[i]):
            start = i + 1
    return messages[start : end + 1], messages[end + 1 :]


def session_phases(messages, trailing=()):
    """Map the phase names of one session to milliseconds.

    Phase names: `Session loaded`, each top-level step as logged, `Preload/<part>`
    for the engine parts of the preload detail, `ParseAllExtensions/<ext>`,
    `StartupScript/<ext>`, `BuildUI/<ext>`, `Build+Load/<ext>` and
    `SmartButton/<ext>/<name>`. `Agent warm-up` is read from the session and from
    `trailing`, because the warm-up finishes asynchronously, possibly after the
    summary line. A warm-up with a nonzero exit code is not a timing: it is
    reported as its own phase, `Agent warm-up failed (exit code <n>)`.
    """
    phases = {}
    for message in messages:
        match = SESSION_LOADED.match(message)
        if match:
            phases["Session loaded"] = int(match.group(1))
            continue
        match = BUILD_LOAD.match(message)
        if match:
            phases["Build+Load/" + match.group(1)] = int(match.group(2)) + int(
                match.group(3)
            )
            continue
        match = CHILD.match(message)
        if match:
            _record_child(phases, match.group(1), int(match.group(2)))
            continue
        match = STEP.match(message)
        if match:
            _record_step(phases, match.group(1), int(match.group(2)), match.group(3))
    for message in [*messages, *trailing]:
        match = WARM_UP.match(message)
        if match:
            exit_code = int(match.group(1))
            name = (
                "Agent warm-up"
                if exit_code == 0
                else "%s (exit code %d)" % (FAILED_WARM_UP, exit_code)
            )
            phases[name] = int(match.group(2))
    return phases


def _record_child(phases, name, ms):
    match = SMART_BUTTON.match(name)
    if match:
        phases["SmartButton/" + match.group(1) + "/" + match.group(2)] = ms
        return
    match = PARSE.match(name)
    if match:
        extension = match.group(1).removesuffix(".extension")
        phases["ParseAllExtensions/" + extension] = ms


def _record_step(phases, name, ms, detail):
    match = STARTUP_SCRIPT.match(name)
    if match:
        phases["StartupScript/" + match.group(1)] = ms
        return
    match = BUILD_UI.match(name)
    if match:
        phases["BuildUI/" + match.group(1)] = ms
        return
    phases[name + (" (not in total)" if detail == "not in total" else "")] = ms
    if name == "Preload" and detail:
        for part, part_ms in PRELOAD_PART.findall(detail):
            phases["Preload/" + part] = int(part_ms)


def parse_log(path):
    """Return the phases of the last session of a runtime log.

    A reload that started after the last `Session loaded` line and never
    logged its own is reported on stderr, because the phases then belong to
    the previous load. Warm-up lines after that reload's start belong to the
    unfinished load and are ignored.

    Raises:
        SystemExit: The log cannot be read or holds no `Session loaded` line.
    """
    try:
        messages = read_messages(path)
    except OSError as error:
        raise SystemExit("cannot read %s: %s" % (path, error.strerror or error))
    session, trailing = last_session(messages)
    if not session:
        raise SystemExit("no 'Session loaded' line in " + path)
    unfinished = next(
        (i for i, message in enumerate(trailing) if RELOAD_START.match(message)), None
    )
    if unfinished is not None:
        trailing = trailing[:unfinished]
        print(
            "warning: %s: a reload started after the last 'Session loaded' line "
            "and did not finish; the previous load is reported, and warm-up "
            "lines after the reload start are ignored" % path,
            file=sys.stderr,
        )
    return session_phases(session, trailing)


def parse_logs(paths):
    """Return the phases of the last session of each log."""
    return [parse_log(path) for path in paths]


def median_phases(sessions):
    """Reduce per-log phase maps to the median per phase.

    A phase that only some logs have is the median of those logs; see
    `sample_counts` for how many.
    """
    names = {name for session in sessions for name in session}
    return {
        name: statistics.median(s[name] for s in sessions if name in s)
        for name in sorted(names)
    }


def sample_counts(sessions):
    """Return, per phase, the number of per-log phase maps that have it."""
    names = {name for session in sessions for name in session}
    return {name: sum(name in s for s in sessions) for name in names}


def compare(a, b, min_ms, a_counts=None, b_counts=None):
    """Compare two phase maps.

    Phases whose larger value is under `min_ms` are left out, except failed
    agent warm-ups, which are always kept. Rows come sorted
    by the absolute difference in milliseconds, largest first, where a phase
    that one side lacks counts as zero there. The optional counts, from
    `sample_counts`, fill in how many logs each median is taken over.
    """
    rows = []
    for phase in set(a) | set(b):
        x, y = a.get(phase), b.get(phase)
        if (
            not phase.startswith(FAILED_WARM_UP)
            and max(v for v in (x, y) if v is not None) < min_ms
        ):
            continue
        pct = (y - x) / x * 100.0 if x and y is not None else None
        rows.append(
            Row(
                phase,
                x,
                y,
                pct,
                a_counts.get(phase) if a_counts else None,
                b_counts.get(phase) if b_counts else None,
            )
        )
    rows.sort(key=lambda row: (-abs((row.b or 0) - (row.a or 0)), row.phase))
    return rows


def render(rows):
    """Format rows as a fixed-width text table."""
    lines = ["%-64s %10s %10s %9s %7s" % ("phase", "A ms", "B ms", "delta %", "n A/B")]
    for row in rows:
        lines.append(
            "%-64s %10s %10s %9s %7s"
            % (
                row.phase,
                "-" if row.a is None else "%.0f" % row.a,
                "-" if row.b is None else "%.0f" % row.b,
                "n/a" if row.delta_pct is None else "%+.1f" % row.delta_pct,
                "%s/%s"
                % (
                    "-" if row.a_samples is None else row.a_samples,
                    "-" if row.b_samples is None else row.b_samples,
                ),
            )
        )
    return "\n".join(lines)


def main(argv=None):
    """Run the command line interface and return the process exit code."""
    parser = argparse.ArgumentParser(
        description="Compare the [PERF] phases of the last session of pyRevit runtime logs.",
    )
    parser.add_argument(
        "--a",
        nargs="+",
        required=True,
        metavar="LOG",
        help="baseline logs, reduced to the median",
    )
    parser.add_argument(
        "--b",
        nargs="+",
        required=True,
        metavar="LOG",
        help="candidate logs, reduced to the median",
    )
    parser.add_argument(
        "--min-ms",
        type=float,
        default=50.0,
        help="hide phases under this in both sides (default 50)",
    )
    parser.add_argument("--json", action="store_true", help="print the rows as JSON")
    args = parser.parse_args(argv)
    a_sessions = parse_logs(args.a)
    b_sessions = parse_logs(args.b)
    rows = compare(
        median_phases(a_sessions),
        median_phases(b_sessions),
        args.min_ms,
        sample_counts(a_sessions),
        sample_counts(b_sessions),
    )
    if args.json:
        print(json.dumps([row._asdict() for row in rows], indent=2))
    else:
        print(render(rows))
    return 0


if __name__ == "__main__":
    sys.exit(main())
