using pyRevitLabs.Json;
using pyRevitCLI;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class McpRunResultsTests {
    private static JObject Error(string type, string message, string failingLine = null) {
        var error = new JObject { ["type"] = type, ["message"] = message };
        if (failingLine != null)
            error["traceback"] = "Traceback (most recent call last):\n  File \"<agent-script>\", line 3, in <module>\n    "
                + failingLine + "\n" + type + ": " + message;
        return error;
    }

    private static JObject Changes(int added = 0, int modified = 0, int deleted = 0) {
        return new JObject {
            ["added_count"] = added,
            ["modified_count"] = modified,
            ["deleted_count"] = deleted,
            ["by_category"] = new JObject(),
            ["added"] = new JArray(Enumerable.Range(1, added).Select(id => new JObject { ["id"] = id })),
        };
    }

    private static JObject Run(string mode = "query", JObject changes = null, JObject extra = null) {
        var run = new JObject {
            ["status"] = "ok",
            ["run_id"] = "abc123",
            ["mode"] = mode,
            ["decision"] = "rolled_back",
            ["elapsed_ms"] = 12,
            ["changes"] = changes ?? Changes(),
            ["warnings"] = new JArray(),
            ["failures"] = new JArray(),
            ["dialogs"] = new JArray(),
            ["blocked"] = new JArray(),
            ["opened_documents"] = new JArray(),
            ["closed_documents"] = new JArray(),
            ["unclosed_documents"] = new JArray(),
        };
        if (extra != null)
            run.Merge(extra);
        return run;
    }

    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public class CompactTests {
        [Fact]
        public void StatusAndRunIdLeadTheResult() {
            var names = PyRevitMcpRunResults.Compact(Run()).Properties().Select(property => property.Name).ToList();

            Assert.Equal("status", names[0]);
            Assert.Equal("run_id", names[1]);
        }

        [Fact]
        public void QueryRunsDropTheDecisionAndModifyRunsKeepIt() {
            Assert.Null(PyRevitMcpRunResults.Compact(Run("query"))["decision"]);
            Assert.Equal("rolled_back", PyRevitMcpRunResults.Compact(Run("modify"))["decision"].Value<string>());
        }

        [Fact]
        public void RecklessRunsAreMarkedAndCheckedRunsAreNot() {
            Assert.Null(PyRevitMcpRunResults.Compact(Run())["reckless"]);
            Assert.True(PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["reckless"] = true }))["reckless"].Value<bool>());
        }

        [Fact]
        public void ARollbackFailureReasonIsKeptForEveryMode() {
            var extra = new JObject { ["decision"] = "rollback_incomplete", ["rollback_failure"] = "Revit returned Pending." };

            Assert.Equal("Revit returned Pending.", PyRevitMcpRunResults.Compact(Run("query", extra: extra))["rollback_failure"].Value<string>());
            Assert.Null(PyRevitMcpRunResults.Compact(Run("modify"))["rollback_failure"]);
        }

        [Fact]
        public void EmptyBookkeepingIsDropped() {
            var compact = PyRevitMcpRunResults.Compact(Run());

            foreach (var key in new[] {
                "changes", "warnings", "failures", "dialogs", "blocked", "exports", "output", "result", "approval", "since_last_call",
                "opened_documents", "closed_documents", "unclosed_documents",
            })
                Assert.Null(compact[key]);
        }

        [Fact]
        public void WhatTheUserChangedSinceTheLastCallIsKept() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject {
                ["since_last_call"] = new JObject { ["edits"] = new JArray(new JObject { ["document"] = "doc-1", ["modified"] = 2 }) },
            }));

            Assert.Equal(2, compact["since_last_call"]["edits"][0].Value<int>("modified"));
        }

        [Fact]
        public void NonEmptyBookkeepingIsKept() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject {
                ["warnings"] = new JArray("lost commit"),
                ["failures"] = new JArray(new JObject { ["severity"] = "Warning" }),
                ["dialogs"] = new JArray(new JObject { ["message"] = "hi" }),
                ["blocked"] = new JArray(new JObject { ["operation"] = "save" }),
                ["opened_documents"] = new JArray(new JObject { ["key"] = "doc-5", ["title"] = "Family1" }),
                ["closed_documents"] = new JArray("background"),
                ["unclosed_documents"] = new JArray("stuck"),
                ["exports"] = new JArray(@"C:\runs\exports\A101.png"),
                ["approval"] = "user",
            }));

            foreach (var key in new[] {
                "warnings", "failures", "dialogs", "blocked", "opened_documents", "closed_documents", "unclosed_documents", "exports",
            })
                Assert.Single((JArray)compact[key]);
            Assert.Equal("doc-5", compact["opened_documents"][0].Value<string>("key"));
            Assert.Equal("user", compact["approval"].Value<string>());
        }

        [Fact]
        public void ExportsAreCappedAtTwentyAndPointToGetRun() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject {
                ["exports"] = new JArray(Enumerable.Range(0, 25).Select(index => $"sheet-{index}.png")),
            }));

            Assert.Equal(20, ((JArray)compact["exports"]).Count);
            Assert.Contains("25", compact.Value<string>("exports_note"));
            Assert.Contains("get_run", compact.Value<string>("exports_note"));
        }

        [Fact]
        public void AddedIdsAreCappedAtTwentyAndPointToGetRun() {
            var compact = PyRevitMcpRunResults.Compact(Run("modify", Changes(added: 25)));

            Assert.Equal(20, ((JArray)compact["changes"]["added_ids"]).Count);
            Assert.Contains("get_run", compact["changes"].Value<string>("details"));
        }

        [Fact]
        public void ModifiedElementsAreDescribedInline() {
            var changes = Changes(modified: 1);
            changes["modified"] = new JArray(new JObject {
                ["id"] = 7,
                ["category"] = "Project Information",
                ["name"] = "Project Information",
                ["class"] = "ProjectInfo",
            });

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            var modified = Assert.Single((JArray)compact["modified"]);
            Assert.Equal("Project Information", modified.Value<string>("category"));
            Assert.Equal("ProjectInfo", modified.Value<string>("class"));
            Assert.Null(compact["details"]);
        }

        [Fact]
        public void DeletedIdsAreListedInline() {
            var changes = Changes(deleted: 2);
            changes["deleted"] = new JArray(4, 5);

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            Assert.Equal(new[] { 4, 5 }, compact["deleted_ids"].Select(id => id.Value<int>()));
            Assert.Null(compact["details"]);
        }

        [Fact]
        public void ModifiedAndDeletedListsAreCappedAtTwentyAndPointToGetRunForUpToFifty() {
            var changes = Changes(modified: 120, deleted: 30);
            changes["modified"] = new JArray(Enumerable.Range(1, 50).Select(id => new JObject { ["id"] = id }));
            changes["deleted"] = new JArray(Enumerable.Range(1, 30));

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            Assert.Equal(20, ((JArray)compact["modified"]).Count);
            Assert.Equal(20, ((JArray)compact["deleted_ids"]).Count);
            Assert.Contains("get_run(run_id) lists up to 50", compact.Value<string>("details"));
        }

        [Fact]
        public void LoadedFamiliesAndTypesAreNamed() {
            var changes = Changes(added: 3);
            changes["added_families"] = new JArray(
                new JObject { ["id"] = 1, ["category"] = null, ["name"] = "Desk", ["class"] = "Family" },
                new JObject { ["id"] = 2, ["category"] = "Furniture", ["name"] = "1200x600", ["class"] = "FamilySymbol" });

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            Assert.Equal(new[] { 1, 2, 3 }, compact["added_ids"].Select(id => id.Value<int>()));
            Assert.Equal(new[] { "Desk", "1200x600" }, compact["added_families"].Select(family => family.Value<string>("name")));
        }

        [Fact]
        public void TheHostSummaryLeadsTheChanges() {
            var changes = Changes(added: 25);
            changes["summary"] = "added 25 elements (Walls)";

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            Assert.Equal("summary", ((JObject)compact).Properties().First().Name);
            Assert.Equal("added 25 elements (Walls)", compact.Value<string>("summary"));
            Assert.Equal(20, ((JArray)compact["added_ids"]).Count);
        }

        [Fact]
        public void AddedFamiliesAreCappedAtTwenty() {
            var changes = Changes(added: 50);
            changes["added_families"] = new JArray(Enumerable.Range(1, 30).Select(id => new JObject { ["id"] = id, ["class"] = "FamilySymbol" }));

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes))["changes"];

            Assert.Equal(20, ((JArray)compact["added_families"]).Count);
        }

        [Fact]
        public void FewAddedElementsNeedNoDetailsPointer() {
            var compact = PyRevitMcpRunResults.Compact(Run("modify", Changes(added: 3)));

            Assert.Equal(3, ((JArray)compact["changes"]["added_ids"]).Count);
            Assert.Null(compact["changes"]["details"]);
        }

        [Fact]
        public void ARunThatOnlyChangedAnotherDocumentKeepsItsChanges() {
            var changes = Changes();
            changes["other_documents"] = new JArray(new JObject { ["document"] = "other", ["rolled_back"] = true });

            var compact = PyRevitMcpRunResults.Compact(Run("modify", changes));

            Assert.True(compact["changes"]["other_documents"][0].Value<bool>("rolled_back"));
        }

        [Fact]
        public void TruncatedResultsExplainHowToPageThem() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["result"] = "x", ["result_truncated"] = true }));

            Assert.True(compact.Value<bool>("result_truncated"));
            Assert.Contains("get_run", compact.Value<string>("result_note"));
        }

        [Fact]
        public void AResultOverTheInlineBudgetIsSummarizedAndPointsToGetRun() {
            var rows = new JArray(Enumerable.Range(0, 2000).Select(index => new JObject { ["id"] = index, ["name"] = "Wall " + index }));
            var result = new JObject { ["rows"] = rows, ["count"] = 2000 };

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["result"] = result }));

            Assert.Null(compact["result"]);
            Assert.True(compact.Value<bool>("result_truncated"));
            Assert.Equal("object", compact["result_summary"].Value<string>("type"));
            Assert.Equal("array(2000)", compact["result_summary"]["fields"].Value<string>("rows"));
            Assert.Equal("number", compact["result_summary"]["fields"].Value<string>("count"));
            Assert.Contains("get_run(run_id, offset=0)", compact.Value<string>("result_note"));
        }

        [Fact]
        public void AResultWithinTheInlineBudgetIsReturnedWhole() {
            var result = new JObject { ["text"] = new string('a', PyRevitMcpRunResults.MaxInlineResultBytes - 20) };

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["result"] = result }));

            Assert.Equal(result, compact["result"]);
            Assert.Null(compact["result_truncated"]);
        }

        [Fact]
        public void AnArrayResultSummaryGivesItsLengthAndFirstItem() {
            var summary = PyRevitMcpRunResults.Summarize(new JArray(new JObject { ["a"] = 1 }, new JObject { ["a"] = 2 }));

            Assert.Equal("array", summary.Value<string>("type"));
            Assert.Equal(2, summary.Value<int>("length"));
            Assert.Equal("object(1 keys)", summary.Value<string>("item"));
        }

        [Fact]
        public void ASummaryOfLongKeyNamesStaysSmallAndSaysKeysWereLeftOut() {
            var result = new JObject();
            for (var index = 0; index < 50; index++)
                result[index + new string('k', 1000)] = 1;

            var summary = PyRevitMcpRunResults.Summarize(result);

            Assert.True(summary.ToString(Formatting.None).Length < PyRevitMcpRunResults.MaxInlineResultBytes / 4);
            Assert.Equal(50, summary.Value<int>("keys"));
            Assert.Contains("of 50 keys", summary.Value<string>("fields_note"));
        }

        [Fact]
        public void ARunWhoseRecordWasNotWrittenReturnsItsResultAndOutputWhole() {
            var result = new JObject { ["text"] = new string('a', PyRevitMcpRunResults.MaxInlineResultBytes + 10) };
            var output = new string('x', PyRevitMcpRunResults.MaxInlineOutputBytes + 10);

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject {
                ["result"] = result,
                ["output"] = output,
                ["record_written"] = false,
            }));

            Assert.Equal(result, compact["result"]);
            Assert.Equal(output, compact.Value<string>("output"));
            Assert.Null(compact["result_truncated"]);
            Assert.False(compact.Value<bool>("record_written"));
        }

        [Fact]
        public void TheResultLimitCountsBytesSoTextOutsideAsciiIsSummarizedSooner() {
            var result = new JObject { ["text"] = new string('\u6587', 12000) };

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["result"] = result }));

            Assert.Null(compact["result"]);
            Assert.True(compact.Value<bool>("result_truncated"));
            Assert.Contains("bytes", compact.Value<string>("result_note"));
        }

        [Fact]
        public void OutputIsCutByBytesWithoutSplittingACharacter() {
            var output = new string('\u6587', 4000) + "\U0001F6AA" + new string('b', 100);

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["output"] = output }));

            var cut = compact.Value<string>("output");
            var strictBytes = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetByteCount(cut);
            Assert.InRange(strictBytes, PyRevitMcpRunResults.MaxInlineOutputBytes - 8, PyRevitMcpRunResults.MaxInlineOutputBytes);
            Assert.StartsWith("\u6587\u6587", cut);
            Assert.EndsWith("\U0001F6AA" + new string('b', 100), cut);
            Assert.True(compact.Value<bool>("output_truncated"));
        }

        [Fact]
        public void ASummaryCountsKeysAsEscapedJsonSoControlCharactersCantInflateIt() {
            var result = new JObject();
            for (var index = 0; index < 50; index++)
                result[index + new string('\u0001', 200)] = 1;

            var summary = PyRevitMcpRunResults.Summarize(result);

            Assert.True(summary.ToString(Formatting.None).Length < 6 * 1024);
            Assert.Contains("of 50 keys", summary.Value<string>("fields_note"));
        }

        [Fact]
        public void TheCliLimitPointsToAgentShowAndKeepsTheRestOfTheResponse() {
            var response = new JObject {
                ["status"] = "ok",
                ["run_id"] = "abc123",
                ["result"] = new JObject { ["text"] = new string('a', PyRevitMcpRunResults.MaxInlineResultBytes + 10) },
                ["output"] = new string('x', PyRevitMcpRunResults.MaxInlineOutputBytes + 10),
                ["timings_ms"] = new JObject { ["total"] = 5 },
            };

            PyRevitMcpRunResults.LimitInline(response, PyRevitMcpRunResults.CliReadResult, PyRevitMcpRunResults.CliReadOutput);

            Assert.Null(response["result"]);
            Assert.Contains("response.json in run_dir", response.Value<string>("result_note"));
            Assert.Contains("pyrevit agent show", response.Value<string>("result_note"));
            Assert.Contains("pyrevit agent show", response.Value<string>("output_note"));
            Assert.Equal(PyRevitMcpRunResults.MaxInlineOutputBytes, response.Value<string>("output").Length);
            Assert.Equal(5, response["timings_ms"].Value<int>("total"));
        }

        [Fact]
        public void OutputOverTheInlineBudgetIsCutAndPointsToGetRun() {
            var output = new string('x', PyRevitMcpRunResults.MaxInlineOutputBytes + 100);

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["output"] = output }));

            Assert.Equal(PyRevitMcpRunResults.MaxInlineOutputBytes, compact.Value<string>("output").Length);
            Assert.True(compact.Value<bool>("output_truncated"));
            Assert.Contains("get_run", compact.Value<string>("output_note"));
        }

        /// <summary>
        ///     Regression for #4548: the inline cut keeps the final line of the output.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void CutOutputKeepsTheLineAScriptPrintsLast() {
            var output = "first line\n" + new string('x', PyRevitMcpRunResults.MaxInlineOutputBytes * 4) + "\nFINAL VERDICT";

            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["output"] = output }));

            Assert.StartsWith("first line\n", compact.Value<string>("output"));
            Assert.EndsWith("\nFINAL VERDICT", compact.Value<string>("output"));
        }

        [Fact]
        public void OutputIsKeptOnlyWhenPresentAndFlagsTruncation() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["output"] = "hello", ["output_truncated"] = true }));

            Assert.Equal("hello", compact.Value<string>("output"));
            Assert.True(compact.Value<bool>("output_truncated"));
        }

        [Fact]
        public void NullResultsAreOmitted() {
            Assert.Null(PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["result"] = JValue.CreateNull() }))["result"]);
        }

        [Fact]
        public void EngineBecomesImplementationAndVersion() {
            var compact = PyRevitMcpRunResults.Compact(Run(extra: new JObject {
                ["engine"] = new JObject { ["implementation"] = "ironpython", ["python"] = "3.4.2" },
            }));

            Assert.Equal("ironpython 3.4.2", compact.Value<string>("engine"));
        }

        [Fact]
        public void ErrorsKeepTypeMessageTracebackAndAHint() {
            var run = Run(extra: new JObject {
                ["status"] = "error",
                ["error"] = Error("AttributeError", "'Autodesk.Revit.DB' object has no attribute 'Wal'", "x = DB.Wal"),
            });

            var error = PyRevitMcpRunResults.Compact(run)["error"];

            Assert.Equal("AttributeError", error.Value<string>("type"));
            Assert.NotNull(error["traceback"]);
            Assert.Contains("lookup_revit_api(name='Wal')", error.Value<string>("hint"));
        }

        [Fact]
        public void ANonTextTracebackIsDropped() {
            var error = new JObject { ["type"] = "timeout", ["message"] = "slow", ["traceback"] = JValue.CreateNull() };

            var shaped = PyRevitMcpRunResults.Compact(Run(extra: new JObject { ["error"] = error }))["error"];

            Assert.Null(shaped["traceback"]);
            Assert.Null(shaped["hint"]);
        }
    }

    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public class HintTests {
        [Fact]
        public void ChangingTheDocumentOutsideATransactionPointsToShowElements() {
            var hint = PyRevitMcpRunResults.HintFor(Error("InvalidOperationException", "Modification of the document outside of transaction"));

            Assert.Contains("show_elements", hint);
            Assert.Contains("run_modify", hint);
        }

        [Fact]
        public void ImportingDbOrUiIsExplained() {
            Assert.Contains("already injected", PyRevitMcpRunResults.HintFor(Error("ImportError", "No module named 'DB'")));
            Assert.Contains("already injected", PyRevitMcpRunResults.HintFor(Error("ImportError", "No module named UI")));
        }

        [Fact]
        public void ANameThatCannotBeImportedPointsToTheLookup() {
            var hint = PyRevitMcpRunResults.HintFor(Error("ImportError", "cannot import name Wall"));

            Assert.Contains("lookup_revit_api(name='Wall')", hint);
        }

        [Fact]
        public void OtherImportErrorsGetNoHint() {
            Assert.Null(PyRevitMcpRunResults.HintFor(Error("ImportError", "No module named 'numpy'")));
        }

        [Fact]
        public void ATypeWithoutAPublicConstructorNamesItsFactories() {
            var hint = PyRevitMcpRunResults.HintFor(Error("TypeError", "cannot create instances of Room because it has no public constructors"));

            Assert.Contains("Room.Create", hint);
            Assert.Contains("doc.Create.NewRoom", hint);
        }

        [Fact]
        public void AReadOnlyAttributeIsExplained() {
            var hint = PyRevitMcpRunResults.HintFor(Error("AttributeError", "attribute 'Name' of 'Room' object is read-only"));

            Assert.Contains("Room.Name is read-only", hint);
        }

        [Fact]
        public void ApiOnlyClassesInCollectorsPointToCategories() {
            var hint = PyRevitMcpRunResults.HintFor(Error("Exception", "Room is not in Revit's native object model"));

            Assert.Contains("OfCategory", hint);
        }

        [Fact]
        public void AManagedExceptionPointsAtTheNetDetails() {
            var hint = PyRevitMcpRunResults.HintFor(Error("Exception", "A managed exception was thrown by the method"));

            Assert.Contains("[.NET: ...]", hint);
        }

        [Fact]
        public void AMissingRevitNamePointsToTheLookup() {
            var hint = PyRevitMcpRunResults.HintFor(Error("AttributeError", "'Autodesk.Revit.DB' object has no attribute 'Wal'", "x = DB.Wal"));

            Assert.Equal("'Wal' does not exist in Autodesk.Revit.DB. Find the right name with lookup_revit_api(name='Wal') before retrying.", hint);
        }

        [Fact]
        public void AMissingFactoryOnATypeNamesTheTypeFromTheFailingLine() {
            var hint = PyRevitMcpRunResults.HintFor(Error("AttributeError", "'type' object has no attribute 'CreateWall'", "w = Wall.CreateWall(doc)"));

            Assert.Contains("Wall has no CreateWall", hint);
            Assert.Contains("doc.Create.New", hint);
        }

        [Fact]
        public void AMissingMemberOnATypeNamesTheTypeOrAdmitsItDoesNotKnow() {
            var named = PyRevitMcpRunResults.HintFor(Error("AttributeError", "'type' object has no attribute 'Purple'", "c = Color.Purple"));
            var unknown = PyRevitMcpRunResults.HintFor(Error("AttributeError", "'type' object has no attribute 'Purple'"));

            Assert.Contains("Color has no member 'Purple'", named);
            Assert.Contains("No class or enum on the failing line has a member 'Purple'", unknown);
        }

        [Fact]
        public void AMissingMemberOnAnObjectSuggestsFilteringByClass() {
            var hint = PyRevitMcpRunResults.HintFor(Error("AttributeError", "'Element' object has no attribute 'Width'"));

            Assert.Contains("Element has no 'Width'", hint);
            Assert.Contains("isinstance()", hint);
        }

        [Fact]
        public void AWrongArgumentCountNamesTheCallFromTheFailingLine() {
            var hint = PyRevitMcpRunResults.HintFor(Error("TypeError", "Create() takes exactly 4 arguments (2 given)", "w = Wall.Create(doc, line)"));

            Assert.Contains("Wrong number of arguments for Create", hint);
            Assert.Contains("lookup_revit_api(name='Wall.Create')", hint);
        }

        [Fact]
        public void APythonListWhereANetCollectionIsExpectedGetsTheConversion() {
            var hint = PyRevitMcpRunResults.HintFor(Error("TypeError", "expected ICollection[ElementId], got list"));

            Assert.Contains("List[DB.ElementId](python_items)", hint);
        }

        [Fact]
        public void ACollectionWithoutAnItemTypeDefaultsToElementId() {
            var hint = PyRevitMcpRunResults.HintFor(Error("TypeError", "expected IList, got tuple"));

            Assert.Contains("List[DB.ElementId](python_items)", hint);
        }

        [Fact]
        public void AnyOtherWrongTypeListsTheCallsOnTheFailingLine() {
            var withCalls = PyRevitMcpRunResults.HintFor(Error("TypeError", "expected Level, got str", "w = Wall.Create(doc, line, 'L1')"));
            var withoutCalls = PyRevitMcpRunResults.HintFor(Error("TypeError", "expected Level, got str"));

            Assert.Contains("expected Level, got str", withCalls);
            Assert.Contains("'Wall.Create'", withCalls);
            Assert.Contains("Check the called method's overloads", withoutCalls);
        }

        [Fact]
        public void ATypeErrorWithNoRecognizedShapeStillGetsTheGenericHint() {
            var hint = PyRevitMcpRunResults.HintFor(Error("TypeError", "something odd"));

            Assert.Contains("Check the Revit API names and signatures", hint);
        }

        [Fact]
        public void OtherErrorTypesGetNoHint() {
            Assert.Null(PyRevitMcpRunResults.HintFor(Error("ValueError", "bad value")));
            Assert.Null(PyRevitMcpRunResults.HintFor(Error("timeout", "too slow")));
        }
    }

    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public class LookupTests {
        [Theory]
        [InlineData("AttributeError", "'Autodesk.Revit.DB' object has no attribute 'Wal'", "Wal")]
        [InlineData("AttributeError", "'Autodesk.Revit.UI' object has no attribute 'TaskDialogX'", "TaskDialogX")]
        [InlineData("AttributeError", "'Element' object has no attribute 'Width'", null)]
        [InlineData("TypeError", "'Autodesk.Revit.DB' object has no attribute 'Wal'", null)]
        [InlineData("AttributeError", "something else", null)]
        public void OnlyAMissingNameOnTheInjectedNamespacesIsReported(string type, string message, string expected) {
            Assert.Equal(expected, PyRevitMcpRunResults.MissingRevitApiName(Error(type, message)));
        }

        [Fact]
        public void AFoundNameBecomesTheScriptSpelling() {
            var hint = PyRevitMcpRunResults.HintFromLookup("Room", new JObject {
                ["found"] = true,
                ["full_name"] = "Autodesk.Revit.DB.Architecture.Room",
            });

            Assert.Equal("'Room' is Autodesk.Revit.DB.Architecture.Room: use DB.Architecture.Room in the script.", hint);
        }

        [Fact]
        public void AnAmbiguousNameListsAtMostSixCandidates() {
            var lookup = new JObject {
                ["ambiguous"] = true,
                ["matches"] = new JArray(Enumerable.Range(1, 8).Select(index => "Autodesk.Revit.DB.Space" + index)),
            };

            var hint = PyRevitMcpRunResults.HintFromLookup("Space", lookup);

            Assert.Contains("DB.Space1", hint);
            Assert.Contains("DB.Space6", hint);
            Assert.DoesNotContain("DB.Space7", hint);
        }

        [Fact]
        public void SuggestionsKeepOnlyRevitTypesAndSkipNestedOnes() {
            var lookup = new JObject {
                ["found"] = false,
                ["suggestions"] = new JArray("Autodesk.Revit.DB.Wall", "Autodesk.Revit.DB.Wall+Nested", "System.Object"),
            };

            var hint = PyRevitMcpRunResults.HintFromLookup("Wal", lookup);

            Assert.Equal("There is no Revit API type named 'Wal'. Similar types: DB.Wall.", hint);
        }

        [Fact]
        public void WithoutSuggestionsTheHintOnlyStatesTheMiss() {
            var hint = PyRevitMcpRunResults.HintFromLookup("Zzz", new JObject { ["found"] = false, ["suggestions"] = new JArray() });

            Assert.Equal("There is no Revit API type named 'Zzz'.", hint);
        }

        [Fact]
        public void ANullLookupGivesNoHint() {
            Assert.Null(PyRevitMcpRunResults.HintFromLookup("Zzz", null));
        }
    }
}
