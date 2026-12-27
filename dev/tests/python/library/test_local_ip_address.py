"""Check coreutils.get_my_ip without Revit (regression for #4480)."""

import ast
from pathlib import Path
import sys
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

COREUTILS = (
    Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/coreutils/__init__.py"
)

INTER_NETWORK = "InterNetwork"
INTER_NETWORK_V6 = "InterNetworkV6"


class _SocketException(Exception):
    pass


class _Address:
    def __init__(self, text, family=INTER_NETWORK):
        self.AddressFamily = family
        self.text = text

    def __str__(self):
        return self.text


def _load_get_my_ip():
    tree = ast.parse(COREUTILS.read_text(encoding="utf-8"))
    functions = [
        n for n in tree.body if isinstance(n, ast.FunctionDef) and n.name == "get_my_ip"
    ]
    namespace = {}
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(COREUTILS), "exec"),
        namespace,
    )
    return namespace["get_my_ip"]


def _call_get_my_ip(lookup):
    net = types.ModuleType("System.Net")
    net.Dns = types.SimpleNamespace(GetHostAddresses=lookup)
    sockets = types.ModuleType("System.Net.Sockets")
    sockets.AddressFamily = types.SimpleNamespace(InterNetwork=INTER_NETWORK)
    sockets.SocketException = _SocketException
    modules = {
        "System": types.ModuleType("System"),
        "System.Net": net,
        "System.Net.Sockets": sockets,
    }
    with mock.patch.dict(sys.modules, modules):
        return _load_get_my_ip()()


@pytest.mark.regression
class LocalIpAddressTests(unittest.TestCase):
    """The address lookup does not depend on the shape of the computer name."""

    def test_local_host_is_asked_for_without_the_computer_name(self):
        lookup = mock.Mock(return_value=[_Address("192.0.2.10")])

        self.assertEqual("192.0.2.10", _call_get_my_ip(lookup))
        lookup.assert_called_once_with("")

    def test_first_ipv4_address_wins(self):
        addresses = [
            _Address("fe80::1", INTER_NETWORK_V6),
            _Address("192.0.2.10"),
            _Address("198.51.100.1"),
        ]

        self.assertEqual("192.0.2.10", _call_get_my_ip(lambda name: addresses))

    def test_loopback_when_there_is_no_ipv4_address(self):
        addresses = [_Address("fe80::1", INTER_NETWORK_V6)]

        self.assertEqual("127.0.0.1", _call_get_my_ip(lambda name: addresses))

    def test_loopback_when_the_lookup_fails(self):
        lookup = mock.Mock(side_effect=_SocketException())

        self.assertEqual("127.0.0.1", _call_get_my_ip(lookup))


if __name__ == "__main__":
    unittest.main()
