using System;
using System.IO;
using System.Linq;

namespace pyRevitCLI.Tests;

/// <summary>
/// Table of tricky <c>config.toml</c> snippets and the registration state each must map to. The reader fails
/// closed: anything it does not fully understand inside or about the pyrevit table is another install, never absent.
/// A new reader finding becomes one more row.
/// </summary>
[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class CodexTomlReadTests : IDisposable {
    private const string Here = "Here";
    private const string Elsewhere = "Elsewhere";
    private const string Not = "Not";
    private const string Other = "'C:\\other\\pyrevit.exe'";

    private readonly string home = Directory.CreateTempSubdirectory("pyrevit-toml-read-").FullName;

    public void Dispose() => Directory.Delete(home, recursive: true);

    private static string Exe => Environment.ProcessPath;

    private static string ExeBasic => "\"" + Exe.Replace("\\", "\\\\") + "\"";

    private static string ExeWithUnicodeEscape(string escape) =>
        "\"" + escape + Exe.Substring(1).Replace("\\", "\\\\") + "\"";

    private static string UEscape(char c, bool wide) => wide ? "\\U" + ((int)c).ToString("X8") : "\\u" + ((int)c).ToString("X4");

    public static TheoryData<string, string, string> Rows() {
        var exe = "'" + Exe + "'";
        var data = new TheoryData<string, string, string>();
        void Row(string name, string toml, string expected) => data.Add(name, toml, expected);
        Row("literal here", $"[mcp_servers.pyrevit]\ncommand = {exe}\n", Here);
        Row("basic here", $"[mcp_servers.pyrevit]\ncommand = {ExeBasic}\n", Here);
        Row("trailing comment", $"[mcp_servers.pyrevit]\ncommand = {exe} # mine\n", Here);
        Row("crlf", $"[mcp_servers.pyrevit]\r\ncommand = {exe}\r\nargs = [\"mcp\"]\r\n", Here);
        Row("bom", $"\uFEFF[mcp_servers.pyrevit]\ncommand = {exe}\n", Here);
        Row("quoted header", $"[mcp_servers.\"pyrevit\"]\ncommand = {exe}\n", Here);
        Row("spaced header", $"[ mcp_servers . pyrevit ]\ncommand = {exe}\n", Here);
        Row("quoted command key", $"[mcp_servers.pyrevit]\n\"command\" = {exe}\n", Here);
        Row("u escape here", $"[mcp_servers.pyrevit]\ncommand = {ExeWithUnicodeEscape(UEscape(Exe[0], false))}\n", Here);
        Row("U escape here", $"[mcp_servers.pyrevit]\ncommand = {ExeWithUnicodeEscape(UEscape(Exe[0], true))}\n", Here);
        Row("simple escapes elsewhere", "[mcp_servers.pyrevit]\ncommand = \"C:\\\\other\\\\pyrevit.exe\"\n", Elsewhere);
        Row("U escape elsewhere", "[mcp_servers.pyrevit]\ncommand = \"\\U00000043:\\\\other\\\\pyrevit.exe\"\n", Elsewhere);
        Row("invalid escape", "[mcp_servers.pyrevit]\ncommand = \"\\q\"\n", Elsewhere);
        Row("truncated u escape", "[mcp_servers.pyrevit]\ncommand = \"\\u12\"\n", Elsewhere);
        Row("truncated U escape", "[mcp_servers.pyrevit]\ncommand = \"\\U0000004\"\n", Elsewhere);
        Row("surrogate escape", "[mcp_servers.pyrevit]\ncommand = \"\\uD800\"\n", Elsewhere);
        Row("out of range U escape", "[mcp_servers.pyrevit]\ncommand = \"\\U00110000\"\n", Elsewhere);
        Row("quoted text in multiline literal", $"[mcp_servers.pyrevit]\nenv = {{ NOTE = '''\n\"command\" = {exe}\n''' }}\ncommand = {Other}\n", Elsewhere);
        Row("quoted text in multiline basic", $"[mcp_servers.pyrevit]\nenv = {{ NOTE = \"\"\"\ncommand = {exe}\n\"\"\" }}\ncommand = {Other}\n", Elsewhere);
        Row("multiline before the real command", $"[mcp_servers.pyrevit]\nnote = '''\ncommand = {Other}\n'''\ncommand = {exe}\n", Here);
        Row("triple quoted command", $"[mcp_servers.pyrevit]\ncommand = '''{Exe}'''\n", Elsewhere);
        Row("empty command", "[mcp_servers.pyrevit]\ncommand = ''\n", Elsewhere);
        Row("trailing comma", $"[mcp_servers.pyrevit]\ncommand = {exe},\n", Elsewhere);
        Row("no command key", "[mcp_servers.pyrevit]\nargs = [\"mcp\"]\n", Elsewhere);
        Row("commented command", $"[mcp_servers.pyrevit]\n# command = {exe}\ncommand = {Other}\n", Elsewhere);
        Row("command only in a sub-table", $"[mcp_servers.pyrevit]\ncommand = {Other}\n[mcp_servers.pyrevit.tools.x]\ncommand = {exe}\n", Elsewhere);
        Row("dotted key at root", $"mcp_servers.pyrevit.command = {exe}\n", Elsewhere);
        Row("inline mcp_servers", $"mcp_servers = {{ pyrevit = {{ command = {exe} }} }}\n", Elsewhere);
        Row("inline pyrevit in table", $"[mcp_servers]\npyrevit = {{ command = {exe} }}\n", Elsewhere);
        Row("array of tables", $"[[mcp_servers.pyrevit]]\ncommand = {exe}\n", Elsewhere);
        Row("inline mcp_servers without pyrevit", "mcp_servers = { other = { command = 'other.exe' } }\n", Not);
        Row("inline other server in the table", "[mcp_servers]\nother = { command = 'other.exe' }\n", Not);
        Row("dotted key for another server", "mcp_servers.other.command = 'other.exe'\n", Not);
        Row("inline mcp_servers with a pyrevit path but no pyrevit key", "mcp_servers = { other = { command = 'C:\\pyrevit\\x.exe' } }\n", Not);
        Row("inline mcp_servers that is not a table", "mcp_servers = 5\n", Elsewhere);
        Row("FFFFFFFF escape", "[mcp_servers.pyrevit]\ncommand = \"\\UFFFFFFFF\"\n", Elsewhere);
        Row("80000000 escape", "[mcp_servers.pyrevit]\ncommand = \"\\U80000000\"\n", Elsewhere);
        Row("signed u escape", "[mcp_servers.pyrevit]\ncommand = \"\\u+041\"\n", Elsewhere);
        Row("spaced U escape", "[mcp_servers.pyrevit]\ncommand = \"\\U 0041\"\n", Elsewhere);
        Row("non hex u escape", "[mcp_servers.pyrevit]\ncommand = \"\\u00zz\"\n", Elsewhere);
        Row("underscore u escape", "[mcp_servers.pyrevit]\ncommand = \"\\u00_1\"\n", Elsewhere);
        Row("escaped inline key", "mcp_servers = { \"\\u0070yrevit\" = { command = 'C:\\other\\pyrevit.exe' } }\n", Elsewhere);
        Row("escaped table header elsewhere", "[mcp_servers.\"\\u0070yrevit\"]\ncommand = 'C:\\other\\pyrevit.exe'\n", Elsewhere);
        Row("escaped table header here", $"[mcp_servers.\"\\u0070yrevit\"]\ncommand = {exe}\n", Here);
        Row("escaped dotted key", "mcp_servers.\"\\u0070yrevit\".command = 'C:\\other\\pyrevit.exe'\n", Elsewhere);
        Row("escaped pyrevit key in the table", "[mcp_servers]\n\"\\u0070yrevit\" = { command = 'C:\\other\\pyrevit.exe' }\n", Elsewhere);
        Row("escaped mcp_servers key", "\"mcp_\\u0073ervers\" = { pyrevit = { command = 'x' } }\n", Elsewhere);
        Row("undecodable inline key", "mcp_servers = { \"\\q\" = { command = 'x' } }\n", Elsewhere);
        Row("undecodable table header", "[mcp_servers.\"\\q\"]\ncommand = 'C:\\other\\pyrevit.exe'\n", Elsewhere);
        Row("quoted inline key merely containing pyrevit", "mcp_servers = { \"my pyrevit\" = { command = 'x' } }\n", Not);
        Row("quoted header merely containing pyrevit", "[mcp_servers.\"pyrevit2\"]\ncommand = 'x'\n", Not);
        Row("escaped other server key", "mcp_servers = { \"\\u006fther\" = { command = 'x' } }\n", Not);
        Row("array of tables mcp_servers with pyrevit", "[[mcp_servers]]\npyrevit = { command = 'C:\\other\\pyrevit.exe' }\n", Elsewhere);
        Row("array of tables mcp_servers", "[[mcp_servers]]\nname = 'a'\n", Elsewhere);
        Row("array of tables under mcp_servers", "[[mcp_servers.other]]\ncommand = 'x'\n", Elsewhere);
        Row("multiline inline value with pyrevit after it", "mcp_servers = { other = { args = [\n  'a',\n], command = 'x' }, pyrevit = { command = 'C:\\other\\pyrevit.exe' } }\n", Elsewhere);
        Row("multiline inline value without pyrevit", "mcp_servers = { other = { args = [\n  'a',\n] } }\n", Not);
        Row("unfinished inline table", "mcp_servers = { other = {\n", Elsewhere);
        Row("header key with a trailing newline escape", "[mcp_servers.\"pyrevit\\n\"]\ncommand = 'C:\\other\\pyrevit.exe'\n", Not);
        Row("inline key with a trailing newline escape", "mcp_servers = { \"pyrevit\\n\" = { command = 'x' } }\n", Not);
        Row("other server only", $"[mcp_servers.other]\ncommand = {exe}\n", Not);
        Row("empty file", "", Not);
        Row("sub-table only", $"[mcp_servers.pyrevit.tools.x]\napproval_mode = 'approve'\n", Not);
        Row("root command", $"command = {exe}\n[mcp_servers.other]\ncommand = 'x'\n", Not);
        return data;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void SnippetMapsToTheExpectedRegistrationState(string name, string toml, string expected) {
        var path = Path.Combine(home, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, toml);

        var state = McpClient.For(McpClientKind.Codex).GetRegistration(home, home);

        var want = expected switch { Here => RegistrationState.RegisteredHere, Elsewhere => RegistrationState.RegisteredElsewhere, _ => RegistrationState.NotRegistered };
        Assert.True(want == state, name + ": expected " + want + " but got " + state);
    }

    [Fact]
    public void OwnedOnlyUninstallKeepsAnotherInstallWhoseDecoyMentionsThisOne() {
        var path = Path.Combine(home, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, $"[mcp_servers.pyrevit]\nenv = {{ NOTE = '''\n\"command\" = '{Exe}'\n''' }}\ncommand = {Other}\n");
        var before = File.ReadAllBytes(path);
        var previousFound = PyRevitCLIAgentCmds.ClientToolFound;
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        try {
            McpClient.For(McpClientKind.Codex).UninstallFromUserProfile(ownedOnly: true, home, home);
        }
        finally {
            PyRevitCLIAgentCmds.ClientToolFound = previousFound;
        }

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("[mcp_servers.\"other\\q\"]\ncommand = 'x'\n")]
    [InlineData("[mcp_servers.pyrevit]\ncommand = 'x'\nnote = \"\\q\"\n")]
    public void TheWriterRefusesAnythingWithAnUndecodableEscape(string toml) {
        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => CodexToml.Upsert(toml, Exe, CodexToml.ToolTimeoutSeconds));
        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => CodexToml.Remove(toml));
    }

    [Fact]
    public void OwnedOnlyUninstallNeverDeletesATableWhoseKeyCannotBeDecoded() {
        var path = Path.Combine(home, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, $"[mcp_servers.\"other\\q\"]\ncommand = '{Exe}'\n");
        var before = File.ReadAllBytes(path);
        var previousFound = PyRevitCLIAgentCmds.ClientToolFound;
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        try {
            McpClient.For(McpClientKind.Codex).UninstallFromUserProfile(ownedOnly: true, home, home);
        }
        finally {
            PyRevitCLIAgentCmds.ClientToolFound = previousFound;
        }

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("mcp_servers = { \"\\u0070yrevit\" = { command = 'x' } }\n")]
    [InlineData("mcp_servers.\"\\u0070yrevit\".command = 'x'\n")]
    [InlineData("mcp_servers = { pyrevit = { command = 'x' } }\n")]
    [InlineData("[[mcp_servers]]\npyrevit = { command = 'x' }\n")]
    [InlineData("mcp_servers = { other = { args = [\n 'a',\n] }, pyrevit = { command = 'x' } }\n")]
    public void TheWriterRefusesToRewriteUnsupportedDefinitionsOfPyrevit(string toml) {
        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => CodexToml.Upsert(toml, Exe, CodexToml.ToolTimeoutSeconds));
        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => CodexToml.Remove(toml));
    }

    [Fact]
    public void TheWriterReplacesATableWhoseHeaderUsesAnEscapedPyrevitKey() {
        var updated = CodexToml.Upsert("[mcp_servers.\"\\u0070yrevit\"]\ncommand = 'x'\n", Exe, CodexToml.ToolTimeoutSeconds);

        Assert.Single(updated.Split('\n'), l => l.StartsWith("[mcp_servers."));
        Assert.DoesNotContain("command = 'x'", updated);
    }
}
