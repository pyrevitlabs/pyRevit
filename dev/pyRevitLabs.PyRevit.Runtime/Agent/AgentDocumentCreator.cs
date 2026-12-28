using System;
using System.IO;
using System.Linq;
using System.Threading;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Creates the project or family of a <c>create_project</c> or <c>create_family</c> request, or opens the file of an
    /// <c>open_document</c> request, in Revit.
    /// </summary>
    internal static class AgentDocumentCreator {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        /// <summary>
        /// Creates a project from a template, saves it to the requested path and opens it as the
        /// active document, so the user sees the model the agent is about to build.
        /// </summary>
        /// <remarks>
        /// Important: this is a fixed host operation, outside the run guard that cancels
        /// <c>SaveAs</c> for scripts. The policy decides it: <c>readonly</c> refuses, <c>ask</c>
        /// prompts the user, <c>auto</c> proceeds. The file is never overwritten, and a file that was
        /// saved but couldn't be opened is left on disk. No file the request names is touched, not even to
        /// check that it exists, before the policy and the user allow it, because a network path makes
        /// Windows sign in to that server. Revit's own default template is looked up after the policy check, because
        /// the prompt names it. Under <c>ask</c> it needs no open session, since
        /// the prompt is the user's consent, and so it is when the user has just confirmed a looser policy for this
        /// request with no session open (<see cref="ConfirmPolicy"/>); the opened project joins the session when there is one,
        /// and stays open when that session ends.
        /// Main thread only.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>nested_run</c> from inside an agent run, <c>invalid_params</c> when no usable template exists, <c>policy_readonly</c>, <c>declined</c>
        /// when the user answers No, or <c>create_failed</c> when Revit can't create, save or open the project.
        /// </exception>
        public static JToken CreateProject(UIApplication app, AgentNewDocument project, CancellationToken callerGone) {
            return Create(
                app, "project", () => project.ResolveTemplate(app.Application.DefaultProjectTemplate), project, callerGone,
                (application, template) => application.NewProjectDocument(template));
        }

        /// <summary>
        /// Creates a family from a template, saves it to the requested path and opens it as the
        /// active document. The template defaults to the Generic Model family template in Revit's
        /// family template folder.
        /// </summary>
        /// <remarks>
        /// Important: the same fixed host operation, policy and consent as <see cref="CreateProject"/>.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>nested_run</c> from inside an agent run, <c>invalid_params</c> when no usable template exists, <c>policy_readonly</c>, <c>declined</c>
        /// when the user answers No, or <c>create_failed</c> when Revit can't create, save or open the family.
        /// </exception>
        public static JToken CreateFamily(UIApplication app, AgentNewDocument family, CancellationToken callerGone) {
            return Create(
                app, "family", () => family.ResolveFamilyTemplate(app.Application.FamilyTemplatePath), family, callerGone,
                (application, template) => application.NewFamilyDocument(template));
        }

        /// <summary>
        /// Opens an existing project or family file as the active document, or activates it when
        /// this Revit already has it open.
        /// </summary>
        /// <remarks>
        /// Important: the same fixed host operation, policy and consent as <see cref="CreateProject"/>.
        /// A workshared project is refused once the user has allowed the request. A document opened here joins
        /// the current session; one that was already open isn't added, so the user adds it in the agent panel.
        /// Either stays open when the session ends, also when an agent's run had opened it. Main thread only.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>nested_run</c> from inside an agent run, <c>policy_readonly</c>, <c>invalid_params</c> for a missing file or a workshared project, <c>declined</c> when the
        /// user answers No, or <c>open_failed</c> when Revit can't read or open the file,
        /// for example because it is loaded as a link in an open model.
        /// </exception>
        public static JToken Open(UIApplication app, AgentOpenDocument request, CancellationToken callerGone) {
            const string operation = "opening a document";
            var policy = CheckAllowed(operation);
            var openBefore = AgentDocuments.Snapshot(app.Application);
            var alreadyOpen = openBefore.FirstOrDefault(open => !open.IsLinked && request.MatchesWithoutDisk(open.PathName));
            RequireConsent(
                policy, operation, () => AgentApproval.ConfirmOpenDocument(
                    app.MainWindowHandle, request.Title, request.Path, alreadyOpen == null && SessionIsOpen, request.MayHoldShortName, callerGone),
                callerGone,
                "The user declined to open the document. Nothing was opened.");
            alreadyOpen = alreadyOpen
                ?? openBefore.FirstOrDefault(open => !open.IsLinked && AgentOpenDocument.IsSamePath(open.PathName, request.Path));
            if (alreadyOpen == null) {
                request.RequireFile();
                RefuseWorkshared(request.Path);
            }
            else if (AgentDocuments.IsSame(app.ActiveUIDocument?.Document, alreadyOpen)) {
                AgentSessions.KeepShownDocument(alreadyOpen);
                return Describe(app, alreadyOpen);
            }
            UIDocument opened;
            try {
                opened = app.OpenAndActivateDocument(request.Path);
            }
            catch (Exception ex) when (IsOpenFailure(ex)) {
                throw new AgentException("open_failed", $"Revit could not open '{request.Path}': {ex.Message}");
            }
            if (opened == null)
                throw new AgentException("open_failed",
                    $"Revit returned no document for '{request.Path}', for example because it is loaded as a link in an open model.");
            if (openBefore.Any(before => AgentDocuments.IsSame(before, opened.Document)))
                AgentSessions.KeepShownDocument(opened.Document);
            else
                AgentSessions.KeepOpenedFile(opened.Document);
            return Describe(app, opened.Document);
        }

        /// <summary>
        /// Asks the user to confirm a looser configured policy before the session gate decides whether a
        /// document request may pass. Main thread only.
        /// </summary>
        /// <returns>Whether the user was asked.</returns>
        /// <exception cref="AgentException">
        /// Without asking, <c>nested_run</c> from inside an agent run or the refusal of a paused session; the
        /// not-run refusal when the caller disconnected while the prompt was up.
        /// </exception>
        public static bool ConfirmPolicy(UIApplication app, CancellationToken callerGone) {
            RefuseInsideRun();
            AgentSessions.CheckOnArrival(sessionNotNeeded: true);
            return AgentRunService.ConfirmLooserPolicy(app, callerGone);
        }

        private static void RefuseInsideRun() {
            if (AgentSessions.Tracker.IsRunExecuting)
                throw new AgentException("nested_run", "A document can't be created or opened from inside an agent run.");
        }

        private static bool SessionIsOpen => AgentSessions.Tracker.State != AgentSessionState.Inactive;

        /// <remarks>
        /// Invariant: without a session, the user consented to this one file only, so the answer names
        /// no other open document.
        /// </remarks>
        private static JToken Describe(UIApplication app, Document document) {
            if (SessionIsOpen)
                return AgentContext.Describe(app);
            return new JObject {
                ["document"] = new JObject {
                    ["key"] = AgentDocuments.Keys.KeyOf(document),
                    ["title"] = document.Title,
                    ["path"] = document.PathName,
                    ["in_session"] = false,
                },
                ["session"] = AgentSessions.Describe(),
            };
        }

        /// <returns>The policy the request runs under; see <see cref="AgentPermissions.ForDocumentRequest"/>.</returns>
        /// <exception cref="AgentException"><c>nested_run</c> or <c>policy_readonly</c>.</exception>
        private static AgentPolicy CheckAllowed(string operation) {
            RefuseInsideRun();
            AgentHost.RefreshConfigIfChanged();
            var policy = AgentPermissions.ForDocumentRequest(AgentRunService.PolicyInForce(), SessionIsOpen);
            AgentPermissions.CheckDocumentOperation(policy, operation, AgentRunService.ReadOnlySetByAdministrator());
            return policy;
        }

        /// <exception cref="AgentException">
        /// <c>declined</c> when the user answers No, the not-run refusal when the caller is gone, or
        /// <c>paused_by_user</c>, <c>paused_by_host</c>, <c>paused_by_agent</c> or <c>policy_readonly</c> when the
        /// session was paused or the policy became <c>readonly</c> while the prompt was up. The not-run refusal
        /// too when the request passed under <c>auto</c> without a prompt and now needs one, because the session
        /// ended or the policy became <c>ask</c> meanwhile.
        /// </exception>
        private static void RequireConsent(
            AgentPolicy policy, string operation, Func<AgentApprovalAnswer> ask, CancellationToken callerGone, string declined) {
            var answer = AgentApprovalAnswer.Approved;
            if (policy == AgentPolicy.Ask)
                using (AgentHost.Activity.BeginApproval())
                    answer = ask();
            if (answer == AgentApprovalAnswer.Declined)
                throw new AgentException("declined", declined);
            if (answer == AgentApprovalAnswer.CallerGone || callerGone.IsCancellationRequested)
                throw AgentException.NotRun("The caller disconnected before the request started.");
            AgentSessions.CheckOnArrival(sessionNotNeeded: true);
            if (CheckAllowed(operation) == AgentPolicy.Ask && policy != AgentPolicy.Ask)
                throw AgentException.NotRun("The agent session ended or the policy changed, so the request now needs the user's approval.");
        }

        private static void RefuseWorkshared(string path) {
            bool workshared;
            try {
                workshared = BasicFileInfo.Extract(path).IsWorkshared;
            }
            catch (Exception ex) when (IsOpenFailure(ex)) {
                throw new AgentException("open_failed", $"Revit could not read '{path}', so it can't tell whether it is workshared: {ex.Message}");
            }
            if (workshared)
                throw AgentOpenDocument.WorksharedRefusal(path);
        }

        private static JToken Create(
            UIApplication app, string noun, Func<string> resolveTemplate, AgentNewDocument request, CancellationToken callerGone,
            Func<Autodesk.Revit.ApplicationServices.Application, string, Document> make) {
            var operation = $"creating a {noun}";
            var policy = CheckAllowed(operation);
            var template = resolveTemplate();
            var path = request.Path;
            RequireConsent(
                policy, operation, () => AgentApproval.ConfirmNewDocument(app.MainWindowHandle, noun, request.Title, template, path, SessionIsOpen, callerGone),
                callerGone,
                $"The user declined to create the {noun}. Nothing was created.");
            request.RequireFiles();
            try {
                AgentSessions.WithoutJoining(() => Save(app.Application, application => make(application, template), path));
            }
            catch (Exception ex) when (IsRevitOrFileFailure(ex)) {
                throw new AgentException("create_failed", $"Revit could not create '{path}': {ex.Message}");
            }
            UIDocument opened;
            try {
                opened = app.OpenAndActivateDocument(path);
            }
            catch (Exception ex) when (IsRevitOrFileFailure(ex)) {
                throw new AgentException("create_failed", $"Revit saved '{path}' but could not open it: {ex.Message}");
            }
            if (opened == null)
                throw new AgentException("create_failed", $"Revit saved '{path}' but returned no document when opening it.");
            AgentSessions.KeepOpenedFile(opened.Document);
            return Describe(app, opened.Document);
        }

        private static void Save(
            Autodesk.Revit.ApplicationServices.Application application,
            Func<Autodesk.Revit.ApplicationServices.Application, Document> make, string path) {
            var created = make(application);
            try {
                created.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = false });
            }
            catch {
                TryClose(created);
                throw;
            }
            if (!TryClose(created))
                throw new AgentException("create_failed",
                    $"Revit saved '{path}' but kept the document open without a window, so it is not shown. Try open_document; if that fails, ask the user to restart Revit.");
        }

        private static bool TryClose(Document document) {
            try {
                if (document.Close(false))
                    return true;
                logger.Warn("Revit kept the temporary new document open.");
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not close the temporary new document.");
            }
            return false;
        }

        private static bool IsOpenFailure(Exception ex) {
            return IsRevitOrFileFailure(ex) || ex is ArgumentException || ex is InvalidOperationException;
        }

        private static bool IsRevitOrFileFailure(Exception ex) {
            return ex is Autodesk.Revit.Exceptions.ApplicationException || ex is IOException || ex is UnauthorizedAccessException;
        }
    }
}
