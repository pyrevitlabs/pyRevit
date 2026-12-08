"""Regression tests for the combined ruff-format and IronPython 2.7 hook (PB-111).

``ruff format`` appends ``**kwargs,`` to multi-line signatures and
``check_ipy2_compat.py --fix`` removes it again. As two hooks they undid each
other and a commit staging such a file could never pass. These tests pin the
contract of the single hook: it ends with the comma removed, and a file that is
already formatted passes unchanged.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import contextlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import pytest

from dev.checks import check_ipy2_compat
from dev.hooks import format_staged_python

MULTI_LINE_KWARGS_SIGNATURE = (
    "def configure(\n"
    "    first_long_parameter_name,\n"
    "    second_long_parameter_name,\n"
    "    third_long_parameter_name,\n"
    "    fourth_long_parameter_name=None,\n"
    "    **kwargs\n"
    "):\n"
    "    return kwargs\n"
)


@pytest.mark.regression
class FormatStagedPythonTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()
        self.library = self.root / "pyrevitlib"
        self.library.mkdir()
        for name, value in (
            ("REPO_ROOT", self.root),
            ("IPY2_SCOPE", self.library),
        ):
            patcher = mock.patch.object(format_staged_python, name, value)
            patcher.start()
            self.addCleanup(patcher.stop)

    def _run(self, path):
        with contextlib.redirect_stdout(io.StringIO()):
            return format_staged_python.main([str(path)])

    def test_formatted_file_with_kwargs_signature_passes_unchanged(self):
        path = self.library / "module.py"
        path.write_text(MULTI_LINE_KWARGS_SIGNATURE, encoding="utf-8")

        self.assertEqual(self._run(path), 0)
        self.assertEqual(path.read_text(encoding="utf-8"), MULTI_LINE_KWARGS_SIGNATURE)

    def test_unformatted_file_is_reformatted_without_kwargs_comma(self):
        path = self.library / "module.py"
        path.write_text(
            MULTI_LINE_KWARGS_SIGNATURE + "\n\nvalue   =  1\n", encoding="utf-8"
        )

        self.assertEqual(self._run(path), 1)
        text = path.read_text(encoding="utf-8")
        self.assertIn("**kwargs\n)", text)
        self.assertNotIn("**kwargs,", text)
        self.assertIn("value = 1", text)
        self.assertEqual(self._run(path), 0)

    def test_kwargs_comma_outside_pyrevitlib_is_left_to_ruff(self):
        path = self.root / "tool.py"
        path.write_text(MULTI_LINE_KWARGS_SIGNATURE, encoding="utf-8")

        self.assertEqual(self._run(path), 1)
        self.assertIn("**kwargs,", path.read_text(encoding="utf-8"))

    def test_no_files_is_a_pass(self):
        self.assertEqual(format_staged_python.main([]), 0)


@pytest.mark.regression
class IncompatibleCommaDetectionTests(unittest.TestCase):
    def _flagged_lines(self, source):
        return [
            comma.start[0]
            for comma, _ in check_ipy2_compat._find_incompatible_commas(source)
        ]

    def test_trailing_comma_after_kwargs_in_a_signature_is_flagged(self):
        self.assertEqual(self._flagged_lines("def f(a, **kw,\n):\n    pass\n"), [1])

    def test_trailing_comma_after_kwargs_on_its_own_line_is_flagged(self):
        source = "f(\n    a,\n    **kw,\n)\n"
        self.assertEqual(self._flagged_lines(source), [3])

    def test_trailing_comma_before_a_comment_is_flagged(self):
        source = "f(\n    a,\n    **kw,  # extra\n)\n"
        self.assertEqual(self._flagged_lines(source), [3])

    def test_power_operator_in_a_list_is_not_flagged(self):
        self.assertEqual(self._flagged_lines("[\n    a**b,\n    c,\n]\n"), [])

    def test_power_operator_in_a_one_item_tuple_is_not_flagged(self):
        self.assertEqual(self._flagged_lines("value = (a**b,)\n"), [])

    def test_dict_unpacking_is_not_flagged(self):
        self.assertEqual(self._flagged_lines("merged = {**a, **b}\n"), [])

    def test_kwargs_followed_by_another_argument_is_not_flagged(self):
        self.assertEqual(self._flagged_lines("call(**kwargs,\n     extra=1)\n"), [])

    def test_fix_leaves_non_kwargs_commas_untouched(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "module.py"
            source = "items = [\n    a**b,\n    c,\n]\nmerged = {**a, **b}\n"
            path.write_text(source, encoding="utf-8")

            check_ipy2_compat.main(["--fix", str(path)])

            self.assertEqual(path.read_text(encoding="utf-8"), source)


if __name__ == "__main__":
    unittest.main()
