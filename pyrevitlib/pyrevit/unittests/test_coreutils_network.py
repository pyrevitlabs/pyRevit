# -*- coding: utf-8 -*-
"""Hosted unit tests for pyrevit.coreutils.get_my_ip.

Run from Revit via the DevTools "Run All Tests" button. The .NET types behind
the lookup sit in assemblies that IronPython has to reference explicitly on
newer Revit years, which only a run inside Revit can show (#4480).
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Unit"

import socket
import unittest

from pyrevit.coreutils import get_my_ip


class GetMyIpTests(unittest.TestCase):
    """The local address is available on every engine and Revit year."""

    def test_returns_an_ipv4_address(self):
        """The lookup loads its .NET types and yields a dotted address."""
        address = get_my_ip()

        self.assertEqual(3, address.count("."))
        socket.inet_aton(address)
