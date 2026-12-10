"""Pre-commit hook: reject Python syntax that IronPython 2.7.12 cannot parse.

pyRevit's default runtime is IronPython 2.7.12, whose parser predates PEP 448
(Additional Unpacking Generalizations, Python 3.5). The most common regression
this causes is a trailing comma after ``*args`` or ``**kwargs`` in a multi-line
signature: ``ruff format`` emits one whenever an exploded parameter list ends
with either, but IPY2 raises ``SyntaxError`` at parse time, which makes the
entire ``pyrevit.forms`` module unloadable. IPY2 accepts the comma in a call;
the check treats calls the same way.

The formatter is opted out for ``pyrevitlib/pyrevit/forms/_ipy_legacy.py`` via the
``ruff-format`` hook's ``exclude`` in ``.pre-commit-config.yaml``. This hook
is the belt-and-suspenders line of defense: it tokenizes every
``pyrevitlib/`` Python file and fails the commit if executable code
includes such a comma - including in modules that load before ``_ipy_legacy.py``
at IronPython startup - so the same bug cannot land again under a different path.

Run standalone for local checks::

    python dev/checks/check_ipy2_compat.py path/to/file.py ...

Use ``--fix`` to remove only the incompatible trailing commas after formatting::

    python dev/checks/check_ipy2_compat.py --fix path/to/file.py ...
"""

import io
import keyword
import sys
import tokenize


def _read_source(path):
    try:
        with open(path, "rb") as source:
            encoding, _ = tokenize.detect_encoding(source.readline)
        with open(path, encoding=encoding, newline="") as source:
            return source.read(), encoding
    except (OSError, SyntaxError, UnicodeDecodeError):
        return None, None


_LAYOUT_TOKENS = (tokenize.COMMENT, tokenize.NL, tokenize.NEWLINE)


def _is_operator(token, *strings):
    return token.type == tokenize.OP and token.string in strings


def _significant_tokens(source):
    try:
        return [
            token
            for token in tokenize.generate_tokens(io.StringIO(source).readline)
            if token.type not in _LAYOUT_TOKENS
        ]
    except (tokenize.TokenError, SyntaxError):
        return []


def _opens_call_or_signature(before_parenthesis):
    if before_parenthesis.type == tokenize.NAME:
        return not keyword.iskeyword(before_parenthesis.string)
    return _is_operator(before_parenthesis, ")", "]")


def _ends_with_unpacked_name(tokens, comma_index):
    before, unpacking, name, comma, after = tokens[comma_index - 3 : comma_index + 2]
    return (
        _is_operator(before, "(", ",")
        and _is_operator(unpacking, "*", "**")
        and name.type == tokenize.NAME
        and _is_operator(comma, ",")
        and _is_operator(after, ")")
    )


def _find_incompatible_commas(source):
    tokens = _significant_tokens(source)
    commas = []
    open_brackets = []
    for index, token in enumerate(tokens):
        if _is_operator(token, "(", "[", "{"):
            open_brackets.append(index)
        elif _is_operator(token, ")", "]", "}"):
            if open_brackets:
                open_brackets.pop()
        elif (
            _is_operator(token, ",")
            and open_brackets
            and open_brackets[-1] > 0
            and _is_operator(tokens[open_brackets[-1]], "(")
            and _opens_call_or_signature(tokens[open_brackets[-1] - 1])
            and _ends_with_unpacked_name(tokens, index)
        ):
            commas.append((token, tokens[index - 2], tokens[index - 1]))
    return commas


def _finding(comma, unpacking, name):
    return comma.start[0], "{}{},".format(unpacking.string, name.string)


def _scan(path):
    source, _ = _read_source(path)
    if source is None:
        return []
    return [_finding(*match) for match in _find_incompatible_commas(source)]


def _remove_incompatible_commas(path):
    source, encoding = _read_source(path)
    if source is None:
        return []

    commas = _find_incompatible_commas(source)
    if not commas:
        return []

    line_offsets = []
    offset = 0
    for line in io.StringIO(source).readlines():
        line_offsets.append(offset)
        offset += len(line)

    source_chars = list(source)
    for comma, _, _ in reversed(commas):
        source_chars.pop(line_offsets[comma.start[0] - 1] + comma.start[1])

    with open(path, "w", encoding=encoding, newline="") as output:
        output.write("".join(source_chars))
    return [_finding(*match) for match in commas]


def main(paths):
    """Check paths for unsupported syntax, optionally removing the commas."""
    fix = paths[:1] == ["--fix"]
    if fix:
        paths = paths[1:]
        for path in paths:
            _remove_incompatible_commas(path)

    findings = [(p, line, snippet) for p in paths for line, snippet in _scan(p)]
    if not findings:
        return 0
    for path, line, snippet in findings:
        print("{}:{}: {}".format(path, line, snippet), file=sys.stderr)
    print(
        "\nIronPython 2.7.12 cannot parse *args, or **kwargs, in a multi-line "
        "signature. Drop the trailing comma.",
        file=sys.stderr,
    )
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
