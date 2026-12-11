"""Pre-commit hook: IronPython 2.7 safe ``ruff format`` for staged Python files.

After formatting, removes the trailing comma after ``*args`` or ``**kwargs``
that IronPython 2.7 cannot parse.

``ruff format`` appends that comma to every exploded signature or call that ends
in either and has no option to stop. Run as two separate hooks, each one undoes
the other, both report "files were modified" and the commit can never pass. Run
together, ruff adds the comma and the fixer removes it again, so the file is
unchanged when the hook ends and pre-commit lets it through.

The fixer only touches files under ``pyrevitlib/``, the same scope as
``check_ipy2_compat.py``. It also runs when ``ruff format`` fails, because ruff
still rewrites the files it could parse.

Exits nonzero (after leaving the formatted files in the working tree) if ruff
failed or any file was changed, so the commit stops for review.
"""

import subprocess
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO_ROOT))

from dev.checks import check_ipy2_compat

IPY2_SCOPE = REPO_ROOT / "pyrevitlib"


def _is_ipy2_target(file_path):
    return IPY2_SCOPE in file_path.parents


def main(argv):
    files = [Path(arg).resolve() for arg in argv]
    if not files:
        return 0

    before = {f: f.read_bytes() for f in files}

    result = subprocess.run(
        [sys.executable, "-m", "ruff", "format", *map(str, files)], cwd=REPO_ROOT
    )
    ipy2_files = [str(f) for f in files if _is_ipy2_target(f)]
    check_ipy2_compat.main(["--fix", *ipy2_files])

    changed = [f for f in files if f.read_bytes() != before[f]]
    for f in changed:
        print(f"formatted: {f.relative_to(REPO_ROOT)}")
    if result.returncode != 0:
        print("format_staged_python: 'ruff format' failed")
        return result.returncode
    if changed:
        print(
            "format_staged_python: files were reformatted - review and re-stage them."
        )
        return 1

    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
