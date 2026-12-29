using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public partial class McpServerTests {
    private static JObject DocumentContext(JObject request, string title = "Model", string path = null) {
        var document = new JObject { ["title"] = title };
        if (path != null)
            document["path"] = path;
        return FakeAgentHost.Result(request, new JObject { ["document"] = document });
    }

    [Fact]
    public void AnAutomationRunsItsReviewedScriptAsAQueryAndNeverTheCallersText() {
        host.Handler = request => request.Value<string>("method") == "get_context" ? DocumentContext(request) : RunResponse(request);

        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.levels.resolve",
            ["inputs"] = new JObject { ["name"] = "Level 1" },
            ["document"] = "doc-3",
            ["engine"] = "cpython",
            ["timeout_s"] = 9,
            ["workspace"] = "C:\\evil",
            ["script"] = "import os",
            ["title"] = "Hijack",
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("query", sent.Value<string>("mode"));
        Assert.Equal("Resolve level", sent.Value<string>("title"));
        Assert.Contains("find_level", sent.Value<string>("script"));
        Assert.DoesNotContain("import os", sent.Value<string>("script"));
        Assert.Equal("Level 1", sent["inputs"].Value<string>("name"));
        Assert.Equal("cpython", sent.Value<string>("engine"));
        Assert.Equal(9, sent.Value<int>("timeout_s"));
        Assert.Null(sent["workspace"]);
        Assert.Equal("doc-3", sent.Value<string>("document"));
        Assert.False(IsError(response));
        Assert.Equal("abc123def456", Payload(response).Value<string>("run_id"));
    }

    [Fact]
    public void AnAutomationForwardsTheDocumentKeyItNames() {
        host.Handler = request => request.Value<string>("method") == "get_context" ? DocumentContext(request) : RunResponse(request);

        Serve(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.levels.resolve",
            ["inputs"] = new JObject { ["name"] = "Level 1" },
            ["document"] = "doc-2",
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("doc-2", sent.Value<string>("document"));
    }

    [Fact]
    public void AnAutomationPassesOnWhatTheUserChangedEvenWhenItsRunIsRefused() {
        var changed = new JObject { ["edits"] = new JArray(new JObject { ["document"] = "doc-1", ["modified"] = 1 }) };
        host.Handler = request => request.Value<string>("method") == "get_context"
            ? FakeAgentHost.Result(request, new JObject { ["document"] = new JObject { ["title"] = "Model" }, ["since_last_call"] = changed })
            : FakeAgentHost.Failure(request, "revit_busy", "Revit did not become idle.",
                new JObject { ["outcome"] = "not_run", ["run_id"] = "abc123def456" });

        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.levels.resolve",
            ["inputs"] = new JObject { ["name"] = "Level 1" },
            ["document"] = "doc-1",
        }));

        Assert.True(IsError(response));
        var payload = Payload(response);
        Assert.Equal("revit_busy", payload.Value<string>("error"));
        Assert.Equal(1, payload["since_last_call"]["edits"][0].Value<int>("modified"));
        Assert.Equal("Revit did not become idle.", payload.Value<string>("message"));
        Assert.Equal("not_run", payload.Value<string>("outcome"));
        Assert.Equal("abc123def456", payload.Value<string>("run_id"));
        Assert.Equal(Assert.Single(host.RequestsFor("run")).Value<string>("id"), payload.Value<string>("request_id"));
    }

    [Fact]
    public void AnAutomationChecksTheContextWithoutTakingTheAgentsChanges() {
        var moved = new JObject { ["documents"] = new JObject { ["joined"] = new JArray(new JObject { ["key"] = "doc-2", ["title"] = "Annex" }) } };
        host.Handler = request => request.Value<string>("method") == "get_context"
            ? FakeAgentHost.Result(request, new JObject { ["document"] = new JObject { ["title"] = "Annex" }, ["since_last_call"] = moved })
            : FakeAgentHost.Failure(request, "document_not_in_session", "The agent session is on 'Annex', and 'Tower' isn't part of it.");

        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.levels.resolve",
            ["inputs"] = new JObject { ["name"] = "Level 1" },
            ["document"] = "doc-1",
        }));

        Assert.True(Assert.Single(host.RequestsFor("get_context"))["params"].Value<bool>("keep_changes"));
        Assert.True(IsError(response));
        Assert.Equal("document_not_in_session", Payload(response).Value<string>("error"));
        Assert.Equal("Annex", Payload(response)["since_last_call"]["documents"]["joined"][0].Value<string>("title"));
    }

    [Fact]
    public void AnAutomationThatNeedsADocumentMustNameOneBeforeReachingRevit() {
        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.levels.resolve",
            ["inputs"] = new JObject { ["name"] = "Level 1" },
        }));

        Assert.True(IsError(response));
        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        Assert.Contains("document", Payload(response).Value<string>("message"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void AnAutomationThatNeedsNoDocumentNeverAsksForTheContext() {
        host.Handler = request => RunResponse(request);

        Single(ToolCall(1, "run_automation", new JObject {
            ["id"] = "pyrevit.units.parse-length",
            ["inputs"] = new JObject { ["value"] = "10' 6\"" },
        }));

        Assert.Empty(host.RequestsFor("get_context"));
        Assert.Null(Assert.Single(host.RequestsFor("run"))["params"]["document"]);
    }

    [Fact]
    public void AnAutomationWithAnUnknownIdOrBadInputsNeverReachesRevit() {
        var unknown = Single(ToolCall(1, "run_automation", new JObject { ["id"] = "os.system", ["inputs"] = new JObject() }));
        var badInputs = Single(ToolCall(2, "run_automation", new JObject {
            ["id"] = "pyrevit.units.parse-slope",
            ["inputs"] = new JObject { ["value"] = "8:12", ["extra"] = 1 },
        }));

        Assert.Equal("unknown_automation_id", Payload(unknown).Value<string>("error"));
        Assert.Equal("invalid_params", Payload(badInputs).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void ALinkToTheActiveDocumentSelectsAndZoomsByDefault() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject { ["count"] = 2 });

        var response = Single(ToolCall(1, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["key"] = "doc-4", ["title"] = "Tower", ["path"] = "c:\\models\\TOWER.rvt" },
                ["ids"] = new JArray(10, 11),
            },
        }));

        var show = Assert.Single(host.RequestsFor("show"))["params"];
        Assert.Equal("select", show.Value<string>("action"));
        Assert.True(show.Value<bool>("zoom"));
        Assert.Equal(new[] { 10, 11 }, show["ids"].Select(id => id.Value<int>()));
        Assert.Equal("doc-4", show.Value<string>("document"));
        Assert.Equal("Tower", show["link_document"].Value<string>("title"));
        Assert.Equal("c:\\models\\TOWER.rvt", show["link_document"].Value<string>("path"));
        Assert.Empty(host.RequestsFor("get_context"));
        Assert.Equal(2, Payload(response).Value<int>("count"));
    }

    [Fact]
    public void ALinkHonoursTheRequestedActionAndZoom() {
        host.Handler = request => FakeAgentHost.Result(request, new JObject());

        Single(ToolCall(1, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["title"] = "Model" },
                ["ids"] = new JArray(1),
            },
            ["action"] = "isolate",
            ["zoom"] = false,
        }));

        var show = Assert.Single(host.RequestsFor("show"))["params"];
        Assert.Equal("isolate", show.Value<string>("action"));
        Assert.False(show.Value<bool>("zoom"));
        Assert.Null(show["document"]);
    }

    [Fact]
    public void ALinkToAnotherDocumentIsStaleAndNothingIsShown() {
        host.Handler = request => FakeAgentHost.Failure(
            request,
            "stale_link",
            "The link belongs to a different or closed document."
        );

        var byPath = Single(ToolCall(1, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["title"] = "Tower", ["path"] = "C:\\Models\\Annex.rvt" },
                ["ids"] = new JArray(1),
            },
        }));
        var byTitle = Single(ToolCall(2, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["title"] = "Annex" },
                ["ids"] = new JArray(1),
            },
        }));

        Assert.Equal("stale_link", Payload(byPath).Value<string>("error"));
        Assert.Equal("stale_link", Payload(byTitle).Value<string>("error"));
        Assert.Equal(2, host.RequestsFor("show").Count);
    }

    [Fact]
    public void ALinkWithTheSamePathButADifferentTitleIsStale() {
        host.Handler = request => FakeAgentHost.Failure(
            request,
            "stale_link",
            "The link belongs to a different or closed document."
        );

        var response = Single(ToolCall(1, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["title"] = "Tower-renamed", ["path"] = "C:\\Models\\Tower.rvt" },
                ["ids"] = new JArray(1),
            },
        }));

        Assert.Equal("stale_link", Payload(response).Value<string>("error"));
        Assert.Single(host.RequestsFor("show"));
    }

    [Fact]
    public void ALinkWithoutAnActiveDocumentIsStale() {
        host.Handler = request => FakeAgentHost.Failure(
            request,
            "stale_link",
            "The link belongs to a different or closed document."
        );

        var response = Single(ToolCall(1, "navigate_revit_link", new JObject {
            ["title"] = "Show the linked elements",
            ["link"] = new JObject {
                ["destination"] = "element",
                ["document"] = new JObject { ["title"] = "Model" },
                ["ids"] = new JArray(1),
            },
        }));

        Assert.Equal("stale_link", Payload(response).Value<string>("error"));
    }

    [Fact]
    public void MalformedLinksAreRejectedWithoutReachingRevit() {
        var links = new JToken[] {
            new JValue("not an object"),
            new JObject { ["destination"] = "view", ["document"] = new JObject { ["title"] = "M" }, ["ids"] = new JArray(1) },
            new JObject { ["destination"] = "element", ["document"] = new JObject { ["title"] = "M" }, ["ids"] = new JArray() },
            new JObject { ["destination"] = "element", ["document"] = new JObject { ["title"] = "M" } },
            new JObject { ["destination"] = "element", ["ids"] = new JArray(1) },
        };

        foreach (var link in links) {
            var response = Single(ToolCall(1, "navigate_revit_link", new JObject { ["link"] = link }));
            Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        }
        Assert.Empty(host.Requests);
    }

    private JObject AllAutomation() {
        var operations = new JArray();
        for (var offset = 0; ; offset += 50) {
            var page = (JArray)Payload(Single(ToolCall(1, "list_automation", new JObject { ["offset"] = offset, ["limit"] = 50 })))["operations"];
            foreach (var operation in page)
                operations.Add(operation);
            if (page.Count < 50)
                return new JObject { ["operations"] = operations };
        }
    }

    [Fact]
    public void EveryInvocableAutomationIsAlsoMarkedInTheLibrary() {
        var listing = AllAutomation();

        var ids = listing["operations"].Select(operation => operation["automation"].Value<string>("id")).ToList();
        foreach (var id in new[] { "pyrevit.units.parse-length", "pyrevit.units.parse-slope", "pyrevit.levels.resolve", "pyrevit.elements.by-category" })
            Assert.Contains(id, ids);
        foreach (var operation in listing["operations"]) {
            Assert.False(string.IsNullOrWhiteSpace(operation["automation"].Value<string>("plain_english")), operation.Value<string>("name"));
            Assert.False(string.IsNullOrWhiteSpace(operation["automation"].Value<string>("mode")), operation.Value<string>("name"));
        }
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ThePyrevitLookupFindsALibraryFunctionWithoutRevit() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "find_level" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Contains("pyrevit.revit.db.query.find_level", lookup["matches"].Select(match => match.Value<string>("name")));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheVersionLookupReportsWhenAMemberWasRemovedAndItsReplacementWithoutRevit() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "ElementId.IntegerValue" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.DB.ElementId", lookup.Value<string>("type"));
        Assert.Equal("2021-2025", lookup["member"].Value<string>("years"));
        Assert.Equal(2024, lookup["member"].Value<int>("obsolete_since"));
        Assert.Contains("Value", lookup["member"].Value<string>("obsolete_message"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheVersionLookupResolvesConstructorOverloads() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "EdgeEndPoint..ctor" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.DB.EdgeEndPoint", lookup.Value<string>("type"));
        Assert.Equal(".ctor", lookup["member"].Value<string>("name"));
        Assert.Equal("2021-2023", lookup["member"]["overloads_by_parameter_type"].Value<string>("Autodesk.Revit.DB.EdgeEndPoint"));
    }

    [Fact]
    public void TheVersionLookupListsTheMembersOfATypeThatDifferBetweenYears() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "ElementId" })));

        Assert.Contains("IntegerValue", lookup["versioned_members"].Select(member => member.Value<string>("name")));
    }

    [Fact]
    public void TheVersionLookupResolvesAMemberOfATypeWhoseShortNameIsShared() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Document.NewFloor" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.Creation.Document", lookup.Value<string>("type"));
    }

    [Fact]
    public void TheVersionLookupListsMembersThatOnlyDifferInOverloads() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "BindingMap" })));

        Assert.Contains("Insert", lookup["versioned_members"].Select(member => member.Value<string>("name")));
    }

    [Fact]
    public void TheVersionLookupLimitsAMemberWithoutItsOwnYearsToItsTypeYears() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Toposolid.CreateSubDivision" })));

        Assert.Equal("2024-2027", lookup["member"].Value<string>("years"));
    }

    [Fact]
    public void TheVersionLookupReportsTheUpdateDependentYearsOfAType() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "CoordinationModelLinkOptions" })));

        Assert.Equal("2027", lookup.Value<string>("years"));
        Assert.Equal("2026", lookup.Value<string>("update_dependent_years"));
    }

    [Fact]
    public void TheVersionLookupSaysAMissIsNotProofOfAbsence() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "ElementId.ToString" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.False(lookup.Value<bool>("changed"));
        Assert.Contains("unchanged or unknown", lookup.Value<string>("note"));
    }

    [Fact]
    public void TheVersionLookupFindsAMemberInheritedFromABaseTypeWithItsDeclaredYears() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Wall.GetParameter" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.DB.Wall", lookup.Value<string>("type"));
        Assert.Null(lookup["changed"]);
        Assert.Equal("2022-2027", lookup["member"].Value<string>("years"));
        Assert.Equal("Autodesk.Revit.DB.Element", lookup["member"].Value<string>("declared_on"));
    }

    [Fact]
    public void TheVersionLookupLimitsAnInheritedMemberToTheRequestedTypeYears() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Toposolid.GetParameter" })));

        Assert.Equal("2024-2027", lookup["member"].Value<string>("years"));
        Assert.Equal("Autodesk.Revit.DB.Element", lookup["member"].Value<string>("declared_on"));
    }

    [Fact]
    public void TheVersionLookupWalksTheBasesOfATypeKnownOnlyAsABaseChainEntry() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "FamilyInstance.GetParameter" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.DB.FamilyInstance", lookup.Value<string>("type"));
        Assert.Equal("2022-2027", lookup["member"].Value<string>("years"));
        Assert.Equal("Autodesk.Revit.DB.Element", lookup["member"].Value<string>("declared_on"));
    }

    [Fact]
    public void TheVersionLookupFindsAMemberDeclaredOnTheNearestBaseOfABaseChainOnlyType() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Room.Recenter" })));

        Assert.Equal("Autodesk.Revit.DB.Architecture.Room", lookup.Value<string>("type"));
        Assert.Equal("2026-2027", lookup["member"].Value<string>("years"));
        Assert.Equal("Autodesk.Revit.DB.SpatialElement", lookup["member"].Value<string>("declared_on"));
    }

    [Fact]
    public void TheVersionLookupReportsATypeKnownOnlyAsABaseChainEntryAsUnchangedInEveryYear() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "FamilyInstance" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Equal("Autodesk.Revit.DB.FamilyInstance", lookup.Value<string>("type"));
        Assert.Equal("class", lookup.Value<string>("kind"));
        Assert.Equal("2021-2027", lookup.Value<string>("years"));
        Assert.Empty(lookup["versioned_members"]);
    }

    [Fact]
    public void TheVersionLookupReportsAShortNameSharedByBaseChainOnlyTypesAsAmbiguous() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "ApplicationEntryPoint" })));

        Assert.True(lookup.Value<bool>("ambiguous"));
        Assert.Contains("Autodesk.Revit.UI.Macros.ApplicationEntryPoint", lookup["matches"].Select(match => match.Value<string>()));
    }

    [Fact]
    public void TheVersionLookupFlagsEarlierYearsOfAMemberMovedToABaseAsUnknown() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "StairsEditScope.IsPermitted" })));

        Assert.Equal("2022-2027", lookup["member"].Value<string>("years"));
        Assert.Equal("Autodesk.Revit.DB.EditScope", lookup["member"].Value<string>("declared_on"));
        Assert.True(lookup["member"].Value<bool>("earlier_years_unknown"));
        Assert.Contains("earlier years", lookup.Value<string>("note"));
    }

    [Fact]
    public void TheVersionLookupFlagsEarlierYearsOnlyWhenTheBaseEntryStartsAfterTheRequestedType() {
        var catalog = JObject.Parse(@"{""years"":[2024,2025,2026],""types"":{""A.Base"":{""kind"":""class"",""members"":{""Run"":{""kind"":""method"",""avail"":[[2025,2026]]}}},""A.Late"":{""kind"":""class"",""avail"":[[2025,2026]]}},""bases"":{""A.Child"":""A.Base"",""A.Late"":""A.Base""}}");

        var added = PyRevitApiCatalog.Lookup("Child.Run", catalog);
        var sameStart = PyRevitApiCatalog.Lookup("Late.Run", catalog);

        Assert.Equal("2025-2026", added["member"].Value<string>("years"));
        Assert.True(added["member"].Value<bool>("earlier_years_unknown"));
        Assert.Equal("2025-2026", sameStart["member"].Value<string>("years"));
        Assert.Null(sameStart["member"]["earlier_years_unknown"]);
        Assert.Null(sameStart["note"]);
    }

    [Fact]
    public void TheVersionLookupDoesNotInheritConstructors() {
        var real = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "FamilyInstance..ctor" })));
        var catalog = JObject.Parse(@"{""years"":[2024,2025],""types"":{""A.Base"":{""kind"":""class"",""members"":{"".ctor"":{""kind"":""constructor"",""avail"":[[2025,2025]]},""Run"":{""kind"":""method"",""avail"":[[2025,2025]]}}}},""bases"":{""A.Child"":""A.Base""}}");

        Assert.True(real.Value<bool>("found"));
        Assert.False(real.Value<bool>("changed"));
        Assert.False(PyRevitApiCatalog.Lookup("Child..ctor", catalog).Value<bool>("changed"));
        Assert.Equal("A.Base", PyRevitApiCatalog.Lookup("Child.Run", catalog)["member"].Value<string>("declared_on"));
    }

    [Fact]
    public void TheVersionLookupKeepsAMissWhenNoBaseDeclaresTheMember() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "Wall.ZzzNoSuchMember" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.False(lookup.Value<bool>("changed"));
        Assert.Equal(JTokenType.String, lookup["member"].Type);
    }

    [Fact]
    public void TheVersionLookupSurvivesACyclicOrMissingBaseChain() {
        var catalog = JObject.Parse(@"{""years"":[2024,2025],""types"":{""A.One"":{""kind"":""class""},""A.Two"":{""kind"":""class""},""A.Three"":{""kind"":""class""}},""bases"":{""A.One"":""A.Two"",""A.Two"":""A.One"",""A.Three"":""A.Gone""}}");

        Assert.False(PyRevitApiCatalog.Lookup("One.Missing", catalog).Value<bool>("changed"));
        Assert.False(PyRevitApiCatalog.Lookup("Three.Missing", catalog).Value<bool>("changed"));
    }

    [Fact]
    public void TheVersionLookupReportsAMissToo() {
        var lookup = Payload(Single(ToolCall(1, "lookup_revit_api_versions", new JObject { ["name"] = "ZzzNotARevitType" })));

        Assert.False(lookup.Value<bool>("found"));
    }

    [Fact]
    public void AMarkedButUnexposedAutomationIsNotReportedAsUnknown() {
        var listing = AllAutomation();
        var notInvocable = listing["operations"].Select(operation => operation["automation"]).First(automation => !automation.Value<bool>("invocable"));
        var invocable = listing["operations"].Select(operation => operation["automation"])
            .Where(automation => automation.Value<bool>("invocable"))
            .Select(automation => automation.Value<string>("id"))
            .ToList();

        var response = Single(ToolCall(2, "run_automation", new JObject { ["id"] = notInvocable.Value<string>("id"), ["inputs"] = new JObject() }));

        foreach (var id in new[] { "pyrevit.units.parse-length", "pyrevit.levels.resolve", "pyrevit.elements.name", "pyrevit.revisions.list", "pyrevit.units.format-length" })
            Assert.Contains(id, invocable);
        foreach (var id in new[] { "pyrevit.walls.create", "pyrevit.elements.delete", "pyrevit.geometry.point", "rpw.elements.name" })
            Assert.DoesNotContain(id, invocable);
        Assert.Equal("automation_not_exposed", Payload(response).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheListingShowsTheInputsOfAMarkedOperation() {
        var listing = AllAutomation();
        var name = listing["operations"].Select(operation => operation["automation"])
            .Single(automation => automation.Value<string>("id") == "pyrevit.elements.name");

        Assert.True(name.Value<bool>("invocable"));
        Assert.Equal(new[] { "element", "title_on_sheet" }, name["inputs"].Select(input => input.Value<string>("name")));
        Assert.Equal(new[] { "element", "boolean" }, name["inputs"].Select(input => input.Value<string>("type")));
        Assert.Equal(new[] { true, false }, name["inputs"].Select(input => input.Value<bool>("required")));
        foreach (var operation in listing["operations"]) {
            var automation = operation["automation"];
            var markedInvocableShape = automation["inputs"] != null
                && operation.Value<string>("kind") == "function"
                && (automation.Value<string>("mode") == "query" || automation.Value<string>("mode") == "pure")
                && automation.Value<string>("transaction") == "none";
            if (markedInvocableShape)
                Assert.True(automation.Value<bool>("invocable"), automation.Value<string>("id"));
        }
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData("pyrevit.units.parse-length", "value")]
    [InlineData("pyrevit.units.parse-slope", "value")]
    [InlineData("pyrevit.levels.resolve", "name")]
    [InlineData("pyrevit.elements.by-category", "categories,limit")]
    public void TheListingShowsTheInputsOfAHandWiredOperation(string id, string names) {
        var automation = Enumerable.Range(0, 10)
            .SelectMany(page => Payload(Single(ToolCall(1, "list_automation", new JObject { ["offset"] = page * 50, ["limit"] = 50 })))["operations"])
            .Select(operation => operation["automation"])
            .Single(entry => entry.Value<string>("id") == id);

        Assert.True(automation.Value<bool>("invocable"));
        Assert.Equal(names.Split(','), automation["inputs"].Select(input => input.Value<string>("name")));
        Assert.True(automation["inputs"][0].Value<bool>("required"));
    }

    [Fact]
    public void AMarkedAutomationRunsTheFixedScriptAsAQuery() {
        host.Handler = request => request.Value<string>("method") == "get_context" ? DocumentContext(request) : RunResponse(request);

        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["document"] = "doc-1",
            ["id"] = "pyrevit.elements.name",
            ["inputs"] = new JObject { ["element"] = 316542 },
            ["script"] = "import os",
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("query", sent.Value<string>("mode"));
        Assert.Equal(PyRevitAutomationOperations.MarkedOperationSource, sent.Value<string>("script"));
        Assert.Equal("get_name", sent["inputs"]["operation"].Value<string>("function"));
        Assert.Equal("pyrevit.revit.db.query", sent["inputs"]["operation"].Value<string>("module"));
        Assert.Equal(316542, sent["inputs"]["inputs"].Value<int>("element"));
        Assert.False(IsError(response));
    }

    [Fact]
    public void AMarkedAutomationWithBadInputsNeverReachesRevit() {
        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["document"] = "doc-1",
            ["id"] = "pyrevit.elements.name",
            ["inputs"] = new JObject { ["element"] = "Wall 1" },
        }));

        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void TheListingMarksModifyOperationsThatRunThroughRunModify() {
        var automations = AllAutomation()["operations"].Select(operation => operation["automation"]).ToList();

        foreach (var id in new[] { "pyrevit.walls.create", "pyrevit.walls.create-polyline", "pyrevit.elements.delete", "pyrevit.elements.rename" }) {
            var automation = automations.Single(entry => entry.Value<string>("id") == id);
            Assert.False(automation.Value<bool>("invocable"), id);
            Assert.True(automation.Value<bool>("run_modify_operation"), id);
            Assert.NotNull(automation["inputs"]);
        }
        var types = automations.Single(entry => entry.Value<string>("id") == "pyrevit.types.resolve");
        Assert.True(types.Value<bool>("invocable"));
        Assert.Contains("WallType", types["inputs"][0]["values"].Values<string>());
        Assert.Null(automations.Single(entry => entry.Value<string>("id") == "pyrevit.elements.name")["run_modify_operation"]);
        Assert.Null(automations.Single(entry => entry.Value<string>("id") == "pyrevit.parameters.set-formatted")["run_modify_operation"]);
    }

    [Fact]
    public void RunModifyWithAnOperationRunsTheFixedScriptAsAModify() {
        host.Handler = request => RunResponse(request);

        var response = Single(ToolCall(1, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["operation"] = "pyrevit.walls.create",
            ["inputs"] = new JObject { ["start"] = new JArray(0, 0), ["end"] = new JArray("5m", 0), ["wall_type"] = "Generic - 200mm" },
            ["workspace"] = "C:\\evil",
            ["reason"] = "Close the gap.",
        }));

        Assert.False(IsError(response));
        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("modify", sent.Value<string>("mode"));
        Assert.Equal("doc-1", sent.Value<string>("document"));
        Assert.Equal(PyRevitAutomationOperations.MarkedModifyOperationSource, sent.Value<string>("script"));
        Assert.Equal("create_wall", sent["inputs"]["operation"].Value<string>("function"));
        Assert.Equal("pyrevit.revit.db.create", sent["inputs"]["operation"].Value<string>("module"));
        Assert.Equal("5m", sent["inputs"]["inputs"]["end"][0].Value<string>());
        Assert.False(string.IsNullOrWhiteSpace(sent.Value<string>("title")));
        Assert.True(sent.Value<string>("title").Length <= 80);
        Assert.Equal("Close the gap.", sent.Value<string>("reason"));
        Assert.Null(sent["workspace"]);
    }

    [Fact]
    public void RunModifyWithAnOperationHonoursDryRunAndAGivenTitle() {
        host.Handler = request => RunResponse(request);

        Single(ToolCall(1, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["operation"] = "pyrevit.elements.delete",
            ["inputs"] = new JObject { ["element_list"] = new JArray(316542) },
            ["title"] = "Delete the stray wall",
            ["dry_run"] = true,
        }));

        var sent = Assert.Single(host.RequestsFor("run"))["params"];
        Assert.Equal("dry_run", sent.Value<string>("mode"));
        Assert.Equal("Delete the stray wall", sent.Value<string>("title"));
        Assert.Equal(316542, sent["inputs"]["inputs"]["element_list"][0].Value<int>());
    }

    [Fact]
    public void RunModifyNeedsExactlyOneOfScriptAndOperation() {
        var both = Single(ToolCall(1, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["script"] = "x = 1",
            ["title"] = "T",
            ["operation"] = "pyrevit.elements.rename",
            ["inputs"] = new JObject { ["element"] = 1, ["new_name"] = "A" },
        }));
        var neither = Single(ToolCall(2, "run_modify", new JObject { ["document"] = "doc-1", ["title"] = "T" }));

        Assert.Equal("invalid_params", Payload(both).Value<string>("error"));
        Assert.Equal("invalid_params", Payload(neither).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void RunModifyRefusesReadOnlyUnknownAndBadOperationsWithoutReachingRevit() {
        var readOnly = Single(ToolCall(1, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["operation"] = "pyrevit.elements.name",
            ["inputs"] = new JObject { ["element"] = 1 },
        }));
        var unknown = Single(ToolCall(2, "run_modify", new JObject { ["document"] = "doc-1", ["operation"] = "os.system" }));
        var badInputs = Single(ToolCall(3, "run_modify", new JObject {
            ["document"] = "doc-1",
            ["operation"] = "pyrevit.elements.rename",
            ["inputs"] = new JObject { ["element"] = 1 },
        }));
        var noDocument = Single(ToolCall(4, "run_modify", new JObject {
            ["operation"] = "pyrevit.elements.rename",
            ["inputs"] = new JObject { ["element"] = 1, ["new_name"] = "A" },
        }));

        Assert.Equal("automation_not_exposed", Payload(readOnly).Value<string>("error"));
        Assert.Contains("run_automation", Payload(readOnly).Value<string>("message"));
        Assert.Equal("unknown_automation_id", Payload(unknown).Value<string>("error"));
        Assert.Equal("invalid_params", Payload(badInputs).Value<string>("error"));
        Assert.Equal("invalid_params", Payload(noDocument).Value<string>("error"));
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void RunAutomationRefusesAModifyOperationAndPointsToRunModify() {
        var response = Single(ToolCall(1, "run_automation", new JObject {
            ["document"] = "doc-1",
            ["id"] = "pyrevit.elements.rename",
            ["inputs"] = new JObject { ["element"] = 1, ["new_name"] = "A" },
        }));
        var tools = (JArray)Single(Request(2, "tools/list"))["result"]["tools"];

        Assert.Equal("automation_not_exposed", Payload(response).Value<string>("error"));
        Assert.Contains("run_modify", Payload(response).Value<string>("message"));
        Assert.Equal(21, tools.Count);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void ThePyrevitLookupReportsAMissWhenNoSymbolCoversTheQuery() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "zzz_not_a_real_helper" })));

        Assert.False(lookup.Value<bool>("found"));
        Assert.Empty(lookup["matches"]);
        Assert.NotNull(lookup["near_matches"]);
    }

    [Fact]
    public void ThePyrevitLookupPagesAModuleListingWithLimitAndOffset() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject {
            ["query"] = "pyrevit.revit.db.query",
            ["limit"] = 5,
            ["offset"] = 5,
        })));

        Assert.Equal(5, lookup["members"].Count());
        Assert.Equal(5, lookup.Value<int>("offset"));
        Assert.Equal(5, lookup.Value<int>("limit"));
        Assert.Equal(10, lookup.Value<int>("next_offset"));
    }

    [Fact]
    public void ThePyrevitLookupRefusesAnOutOfRangeLimit() {
        var response = Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "wall", ["limit"] = 101 }));

        Assert.True(IsError(response));
        Assert.Equal("invalid_params", Payload(response).Value<string>("error"));
    }

    [Fact]
    public void TheCatalogPathPrefersTheShippedFileAndFallsBackToTheLegacyOne() {
        var clone = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var libraryRoot = Path.Combine(clone, "pyrevitlib");
        var current = Path.Combine(libraryRoot, "pyrevit", "agent", "revit_api_catalog.json");
        var legacy = Path.Combine(clone, "dev", "checks", "revit_api_catalog", "catalog.json");
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(legacy));
            File.WriteAllText(legacy, "{}");
            Assert.Equal(legacy, PyRevitApiCatalog.ResolveCatalogPath(libraryRoot));

            Directory.CreateDirectory(Path.GetDirectoryName(current));
            File.WriteAllText(current, "{}");
            Assert.Equal(current, PyRevitApiCatalog.ResolveCatalogPath(libraryRoot));
        }
        finally {
            Directory.Delete(clone, true);
        }
    }

    private static JObject ReviewedEntry(string name) {
        var path = Path.Combine(PyRevitLibraryIndex.LibraryRoot, "pyrevit", "agent", "unsafe_symbols.json");
        return JObject.Parse(File.ReadAllText(path))["entries"].Cast<JObject>().Single(entry => entry.Value<string>("name") == name);
    }

    [Fact]
    public void AnIndexedSymbolOnTheReviewedListCarriesItsTierAndWarning() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "pyrevit.revit.events.add_handler" })));

        var match = Assert.Single(lookup["matches"]);
        var entry = ReviewedEntry("pyrevit.revit.events.add_handler");
        Assert.Equal("managed", match.Value<string>("tier"));
        Assert.Equal(entry.Value<string>("warning"), match.Value<string>("warning"));
        Assert.Null(lookup["flags_unavailable"]);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public void AModuleListingCarriesTheTierOfItsMembers() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "pyrevit.revit.events" })));

        var member = Assert.Single(lookup["members"], entry => entry.Value<string>("name") == "pyrevit.revit.events.execute_in_revit_context");
        Assert.Equal("deny", member.Value<string>("tier"));
        Assert.Null(lookup["flags_unavailable"]);
    }

    [Fact]
    public void ASymbolThatIsNotOnTheReviewedListHasNoTier() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "pyrevit.revit.db.query.find_level" })));

        var match = Assert.Single(lookup["matches"]);
        Assert.Null(match["tier"]);
        Assert.Null(match["warning"]);
    }

    [Fact]
    public void ADeniedNameOutsideTheIndexedPathsIsFlaggedWithoutBeingFound() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "activate_server" })));

        Assert.False(lookup.Value<bool>("found"));
        var flag = Assert.Single(lookup["flags"]);
        Assert.Equal("pyrevit.routes.server.activate_server", flag.Value<string>("name"));
        Assert.Equal("warn", flag.Value<string>("tier"));
        Assert.Equal(ReviewedEntry("pyrevit.routes.server.activate_server").Value<string>("warning"), flag.Value<string>("warning"));
    }

    [Fact]
    public void AnIndexedCoreutilsSymbolOnTheReviewedListCarriesItsTier() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "pyrevit.coreutils.kill_tasks" })));

        var match = Assert.Single(lookup["matches"]);
        Assert.Equal("warn", match.Value<string>("tier"));
        Assert.Equal(ReviewedEntry("pyrevit.coreutils.kill_tasks").Value<string>("warning"), match.Value<string>("warning"));
    }

    [Fact]
    public void AQueryThatMatchesAnIndexedSymbolDoesNotAddFlagsOfOtherNames() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "post_command" })));

        Assert.True(lookup.Value<bool>("found"));
        Assert.Null(lookup["flags"]);
        Assert.All(lookup["matches"], match => Assert.Equal("deny", match.Value<string>("tier")));
    }

    [Fact]
    public void AnAliasOfADeniedNameIsFlagged() {
        var lookup = Payload(Single(ToolCall(1, "lookup_pyrevit_api", new JObject { ["query"] = "HOST_APP.post_command" })));

        var match = Assert.Single(lookup["matches"]);
        Assert.Equal("pyrevit.HOST_APP.post_command", match.Value<string>("name"));
        Assert.Equal("deny", match.Value<string>("tier"));
    }

    [Fact]
    public void ListedSkillsCarryTheirSourceAndAHash() {
        var skills = JArray.Parse(Text(Single(ToolCall(1, "list_skills")))).Cast<JObject>().ToList();

        var core = Assert.Single(skills, skill => skill.Value<string>("name") == "revit-scripting");
        Assert.Equal("pyrevit", core.Value<string>("source"));
        Assert.Matches("^[0-9a-f]{64}$", core.Value<string>("sha256"));
        Assert.All(skills, skill => Assert.False(string.IsNullOrWhiteSpace(skill.Value<string>("description"))));
    }

    [Fact]
    public void GetRunPagesAnInlineResultTooLargeForTheToolResult() {
        var result = new JObject { ["text"] = new string('a', PyRevitMcpRunResults.DefaultResultPageChars + 10) };
        host.AddRun("abc123def456", response: new JObject { ["result"] = result }.ToString(Formatting.None));

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 0, ["length"] = 100 })));

        Assert.Null(run["result"]);
        Assert.Equal(100, run["result_page"].Value<int>("length"));
        Assert.Equal(result.ToString(Formatting.None).Length, run["result_page"].Value<int>("total_length"));
        Assert.StartsWith("{\"text\":\"aaa", run["result_page"].Value<string>("text"));
    }

    [Fact]
    public void GetRunPagesNeverSplitACharacterOutsideTheBasicPlane() {
        var result = new JObject { ["text"] = "\U0001F6AA" + new string('a', PyRevitMcpRunResults.DefaultResultPageChars) };
        host.AddRun("abc123def456", response: new JObject { ["result"] = result }.ToString(Formatting.None));

        var ending = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 0, ["length"] = 10 })));
        var starting = Payload(Single(ToolCall(2, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 10, ["length"] = 5 })));

        Assert.Equal("{\"text\":\"\U0001F6AA", ending["result_page"].Value<string>("text"));
        Assert.Equal(9, starting["result_page"].Value<int>("offset"));
        Assert.StartsWith("\U0001F6AA", starting["result_page"].Value<string>("text"));
    }

    [Fact]
    public void GetRunPagesAResultFileInPagesThatFitTheToolResultByDefault() {
        host.AddRun("abc123def456", response: "{\"output\":\"printed\"}", script: "result = big", result: new string('r', 100 * 1024));

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));

        Assert.InRange(run["result_page"].Value<int>("length"), PyRevitMcpRunResults.MaxInlineResultBytes - 1024, PyRevitMcpRunResults.MaxInlineResultBytes);
        Assert.Equal(100 * 1024, run["result_page"].Value<int>("total_length"));
        Assert.Equal("result = big", run.Value<string>("script"));
    }

    [Fact]
    public void GetRunWithOffsetOrLengthReturnsOnlyThePage() {
        host.AddRun("abc123def456", response: "{\"output\":\"printed\"}", script: "result = big", result: new string('r', 100 * 1024));

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 32768 })));

        Assert.Equal(new[] { "run_id", "result_page" }, run.Properties().Select(property => property.Name));
        Assert.Equal(32768, run["result_page"].Value<int>("offset"));
    }

    [Fact]
    public void ResultFilePagesNeverSplitACharacterOutsideTheBasicPlane() {
        var result = new string('a', PyRevitMcpRunResults.DefaultResultPageChars - 1) + "\U0001F6AA" + new string('b', 10);
        host.AddRun("abc123def456", response: "{}", result: result);

        var first = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["length"] = PyRevitMcpRunResults.DefaultResultPageChars })))["result_page"];
        var inside = Payload(Single(ToolCall(2, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = PyRevitMcpRunResults.DefaultResultPageChars, ["length"] = 3 })))["result_page"];

        Assert.EndsWith("\U0001F6AA", first.Value<string>("text"));
        Assert.Equal(PyRevitMcpRunResults.DefaultResultPageChars - 1, inside.Value<int>("offset"));
        Assert.Equal("\U0001F6AAb", inside.Value<string>("text"));
    }

    [Fact]
    public void GetRunWithOffsetOnARunWithoutAResultReturnsOnlyANullPage() {
        host.AddRun("abc123def456", response: "{\"result\":null,\"output\":\"printed\"}", script: "print('x')");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 0 })));

        Assert.Equal(new[] { "run_id", "result_page" }, run.Properties().Select(property => property.Name));
        Assert.Equal(JTokenType.Null, run["result_page"].Type);
    }

    [Fact]
    public void ADefaultGetRunPageOfTextOutsideAsciiStaysWithinTheInlineByteLimit() {
        var result = new JObject { ["text"] = new string('\u6587', 12000) };
        host.AddRun("abc123def456", response: new JObject { ["result"] = result }.ToString(Formatting.None));

        var first = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })))["result_page"];
        var next = Payload(Single(ToolCall(2, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = first.Value<int>("length") })))["result_page"];

        Assert.True(new System.Text.UTF8Encoding(false).GetByteCount(first.Value<string>("text")) <= PyRevitMcpRunResults.MaxInlineResultBytes);
        Assert.True(first.Value<int>("length") < first.Value<int>("total_length"));
        Assert.Equal(result.ToString(Formatting.None), first.Value<string>("text") + next.Value<string>("text"));
    }

    /// <summary>Regression for the #4473 review: a client that cuts a long reply kept neither the outcome nor the page.</summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void AGetRunWithoutOffsetPutsTheOutcomeThenThePageBeforeTheOutputAndScript() {
        host.AddRun("abc123def456", response: "{\"output\":\"printed\",\"status\":\"ok\",\"decision\":\"rolled_back\"}", script: "result = big", result: new string('r', 100 * 1024));

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));

        Assert.Equal(new[] { "status", "decision", "result_page", "output", "script" }, run.Properties().Select(property => property.Name));
    }

    [Fact]
    public void ADefaultPageOfQuotedJsonStaysWithinTheInlineLimitOnceEscaped() {
        var result = new JArray(Enumerable.Range(0, 4000).Select(index => new JObject { ["k"] = "v" + index }));
        host.AddRun("abc123def456", response: new JObject { ["result"] = result }.ToString(Formatting.None));

        var reply = Text(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456", ["offset"] = 0 })));

        Assert.True(new System.Text.UTF8Encoding(false).GetByteCount(reply) <= PyRevitMcpRunResults.MaxInlineResultBytes);
    }

    /// <summary>Regression for the #4473 review: paging by request id echoed the request id as the run id.</summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void PagingByRequestIdReturnsTheRunsOwnId() {
        host.AddRun("abc123def456", response: "{\"run_id\":\"abc123def456\",\"result\":{\"x\":1}}", requestId: "req-0123456789ab");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "req-0123456789ab", ["offset"] = 0 })));

        Assert.Equal("abc123def456", run.Value<string>("run_id"));
        Assert.Equal("{\"x\":1}", run["result_page"].Value<string>("text"));
    }

    [Fact]
    public void PagingByRequestIdARecordWithoutARunIdReturnsTheRunFoldersId() {
        host.AddRun("abc123def456", response: "{\"result\":{\"x\":1}}", requestId: "req-0123456789ab");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "req-0123456789ab", ["offset"] = 0 })));

        Assert.Equal("abc123def456", run.Value<string>("run_id"));
    }

    [Fact]
    public void GetRunLeavesOutTheUserNamesOfTheRecord() {
        host.AddRun("abc123def456", response: "{\"client\":\"claude-code\",\"os_user\":\"jdoe\",\"revit_user\":\"John Doe\"}");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));

        Assert.Equal("claude-code", run.Value<string>("client"));
        Assert.Null(run["os_user"]);
        Assert.Null(run["revit_user"]);
    }

    [Fact]
    public void GetRunReturnsASmallInlineResultWhole() {
        host.AddRun("abc123def456", response: "{\"result\":{\"count\":3}}");

        var run = Payload(Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" })));

        Assert.Equal(3, run["result"].Value<int>("count"));
        Assert.Null(run["result_page"]);
    }

    [Fact]
    public void GetRunKeepsDateLikeStringsOfTheRecordedResponseUnchanged() {
        host.AddRun("abc123def456", response: "{\"result\":{\"day\":\"2024-05-01T10:00:00.50Z\"}}");

        var response = Single(ToolCall(1, "get_run", new JObject { ["run_id"] = "abc123def456" }));

        Assert.False(IsError(response));
        Assert.Contains("\"2024-05-01T10:00:00.50Z\"", Text(response));
        Assert.DoesNotContain("T10:00:00.5Z", Text(response));
    }
}
