using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using NUnit.Framework;
using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// Regression tests for the Markdown round trip behind <c>output.print_table</c>: the table it
    /// writes must come back from the output window's Markdown parser with every cell intact.
    /// Before the fix an empty last cell was dropped (its row ended one cell short), a row of empty
    /// cells was read as an alignment row, and a <c>|</c> inside a cell, such as the <c>||</c> in the
    /// onclick handler of a <c>linkify</c> link, split the cell.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class ScriptOutputTableMarkdownTests {
        private const string LinkifyLikeCell =
            "<a href=\"revit://outputhelpers?command=select&amp;element[]=1\" "
            + "onclick=\"var appendEvt=window.event||event;return true;\">1</a>";

        [Test]
        public void EmptyLastCell_KeepsItsCell() {
            var html = RenderTable(
                Rows(Row("a", ""), Row("b", "x")),
                new List<string> { "A", "B" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a", "" },
                new[] { "b", "x" },
            }));
        }

        [Test]
        public void EmptyFirstCell_KeepsItsCell() {
            var html = RenderTable(Rows(Row("", "b"), Row("a", "x")), new List<string> { "A", "B" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "", "b" },
                new[] { "a", "x" },
            }));
        }

        [Test]
        public void RowOfEmptyCells_StaysADataRow() {
            var html = RenderTable(
                Rows(Row("a", "b"), Row("", ""), Row("c", "d")),
                new List<string> { "A", "B" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a", "b" },
                new[] { "", "" },
                new[] { "c", "d" },
            }));
        }

        /// <summary>Regression for #4401: a row of dashes was read as an alignment row and not shown.</summary>
        [TestCase("-")]
        [TestCase("---")]
        [TestCase(":-:")]
        public void RowOfDashes_StaysADataRow(string dashes) {
            var html = RenderTable(
                Rows(Row("a", "b"), Row(dashes, dashes), Row("c", "d")),
                new List<string> { "A", "B" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a", "b" },
                new[] { dashes, dashes },
                new[] { "c", "d" },
            }));
        }

        /// <summary>Regression for #4401: with dashes as column names, the first data row became the header.</summary>
        [Test]
        public void ColumnsNamedWithDashes_StayTheHeader() {
            var html = RenderTable(Rows(Row("a", "b")), new List<string> { "-", "-" });

            Assert.That(html, Does.Contain("<th style='text-align:left'>-</th><th style='text-align:left'>-</th>"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] { new[] { "a", "b" } }));
        }

        /// <summary>Regression for #4401: a line break ended the row and spilled the rest below it.</summary>
        [TestCase("\n")]
        [TestCase("\r\n")]
        [TestCase("\r")]
        public void LineBreaksInCells_StayInTheCell(string lineBreak) {
            var html = RenderTable(
                Rows(Row("a" + lineBreak + "b", "c"), Row("d", "e")),
                new List<string> { "A" + lineBreak + "1", "B" });

            Assert.That(html, Does.Contain("<th style='text-align:left'>A<br />1</th>"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a<br />b", "c" },
                new[] { "d", "e" },
            }));
        }

        /// <summary>
        /// Scripts can pass <c>print_md</c> a table that starts with its alignment row. That row still
        /// sets the alignment, also when the next line has no closing pipe and so isn't a table row.
        /// </summary>
        [TestCase("| :---: |\n| A |\n| 1 |")]
        [TestCase("| :---: |\n| ---\n| A |\n| 1 |")]
        public void HandWrittenTableStartingWithAnAlignmentRow_RendersAsBefore(string markdown) {
            var html = ScriptOutput.MarkdownToHtml(markdown);

            Assert.That(html, Does.Contain("<th style='text-align:center'>A</th>"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] { new[] { "1" } }));
        }

        [Test]
        public void TableWithoutColumns_RendersEveryRowAsData() {
            var html = RenderTable(Rows(Row("a", "b"), Row("c", "")), new List<string>());

            Assert.That(html, Does.Not.Contain("<th"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a", "b" },
                new[] { "c", "" },
            }));
        }

        [Test]
        public void PipesInCells_DoNotSplitTheCell() {
            var html = RenderTable(
                Rows(Row(LinkifyLikeCell, "x|y")),
                new List<string> { "Id", "A|B" });

            Assert.That(html, Does.Contain("<th style='text-align:left'>A&#124;B</th>"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { LinkifyLikeCell.Replace("||", "&#124;&#124;"), "x&#124;y" },
            }));
        }

        [Test]
        public void MarkdownEscapedPipes_RenderAsOnePipe() {
            var html = RenderTable(Rows(Row(@"a\|b", "c")), new List<string> { "A", "B" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "a&#124;b", "c" },
            }));
        }

        [Test]
        public void MarkdownLinkTargetsWithPipes_KeepThePipe() {
            var html = RenderTable(
                Rows(Row("[open](https://example.com/?q=a|b&c=1)")),
                new List<string> { "Link" });

            Assert.That(html, Does.Contain("href=\"https://example.com/?q=a|b&amp;c=1\""));
        }

        [Test]
        public void MarkdownLinkTargets_StayOutOfEmphasis() {
            var html = RenderTable(
                Rows(Row("[**open**](https://example.com/&#42;) *tail*")),
                new List<string> { "Link" });

            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "<a href=\"https://example.com/*\" style=\"color:#f39c12;\"><strong>open</strong></a> <em>tail</em>" },
            }));
        }

        [Test]
        public void TextLikeALinkPlaceholder_RendersAsText() {
            Assert.That(ScriptOutput.MarkdownToHtml("a\u00000\u0000b"), Is.EqualTo("<p>a0b</p>"));
            Assert.That(
                ScriptOutput.MarkdownToHtml("[x](u) \u00000\u0000"),
                Is.EqualTo("<p><a href=\"u\" style=\"color:#f39c12;\">x</a> 0</p>"));
        }

        [Test]
        public void HandWrittenMarkdownTables_RenderAsBefore() {
            var html = ScriptOutput.MarkdownToHtml("| A | B |\n| :---: | ---: |\n| 1 | 2 |\n| 3 |");

            Assert.That(html, Does.Contain("<th style='text-align:center'>A</th><th style='text-align:right'>B</th>"));
            Assert.That(BodyRows(html), Is.EqualTo(new[] {
                new[] { "1", "2" },
                new[] { "3" },
            }));
        }

        [Test]
        public void MarkdownAfterATable_RendersOutsideTheTable() {
            var html = ScriptOutput.MarkdownToHtml("| A |\n| --- |\n| 1 |\n\nafter **bold**");

            Assert.That(BodyRows(html), Is.EqualTo(new[] { new[] { "1" } }));
            Assert.That(html, Does.Contain("</table>"));
            Assert.That(html.IndexOf("<p>after <strong>bold</strong></p>", StringComparison.Ordinal), Is.GreaterThan(html.IndexOf("</table>", StringComparison.Ordinal)));
        }

        [Test]
        public void TwoTablesSeparatedByText_RenderAsTwoTables() {
            var html = ScriptOutput.MarkdownToHtml("| A |\n| --- |\n| 1 |\n\nbetween\n\n| B |\n| --- |\n| 2 |");

            Assert.That(Regex.Matches(html, "<table").Count, Is.EqualTo(2));
            Assert.That(html, Does.Contain("<p>between</p>"));
            Assert.That(Regex.Matches(html, "<td[^>]*>(.*?)</td>").Cast<Match>().Select(m => m.Groups[1].Value), Is.EqualTo(new[] { "1", "2" }));
        }

        private static string RenderTable(List<List<string>> rows, List<string> columns) {
            return ScriptOutput.MarkdownToHtml(ScriptOutput.TableToMarkdown(rows, columns, new List<string>()));
        }

        private static List<List<string>> Rows(params List<string>[] rows) {
            return new List<List<string>>(rows);
        }

        private static List<string> Row(params string[] cells) {
            return new List<string>(cells);
        }

        private static List<string[]> BodyRows(string html) {
            var body = Regex.Match(html, "<tbody>(.*)</tbody>", RegexOptions.Singleline).Groups[1].Value;
            var rows = new List<string[]>();
            foreach (Match row in Regex.Matches(body, "<tr>(.*?)</tr>", RegexOptions.Singleline)) {
                var cells = new List<string>();
                foreach (Match cell in Regex.Matches(row.Groups[1].Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline))
                    cells.Add(cell.Groups[1].Value);
                rows.Add(cells.ToArray());
            }
            return rows;
        }
    }
}
