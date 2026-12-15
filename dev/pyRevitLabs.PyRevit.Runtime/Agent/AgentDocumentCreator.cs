using System;
using System.IO;
using System.Linq;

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
        /// saved but couldn't be opened is left on disk. Under <c>ask</c> it needs no open session, since
        /// the prompt is the user's consent; the opened project joins the session when there is one.
        /// Main thread only.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when no usable template exists, <c>policy_readonly</c>, <c>declined</c>
        /// when the user answers No, or <c>create_failed</c> when Revit can't create, save or open the project.
        /// </exception>
        public static JToken CreateProject(UIApplication app, AgentNewDocument project) {
            var template = project.ResolveTemplate(app.Application.DefaultProjectTemplate);
            return Create(app, "project", template, project.Path, application => application.NewProjectDocument(template));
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
        /// <c>invalid_params</c> when no usable template exists, <c>policy_readonly</c>, <c>declined</c>
        /// when the user answers No, or <c>create_failed</c> when Revit can't create, save or open the family.
        /// </exception>
        public static JToken CreateFamily(UIApplication app, AgentNewDocument family) {
            var template = family.ResolveFamilyTemplate(app.Application.FamilyTemplatePath);
            return Create(app, "family", template, family.Path, application => application.NewFamilyDocument(template));
        }

        /// <summary>
        /// Opens an existing project or family file as the active document, or activates it when
        /// this Revit already has it open.
        /// </summary>
        /// <remarks>
        /// Important: the same fixed host operation, policy and consent as <see cref="CreateProject"/>.
        /// A workshared project is refused before the user is asked. A document opened here joins the
        /// current session as the agent's; one that was already open stays as it was, so the user adds
        /// it to the session in the agent panel. Main thread only.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>policy_readonly</c>, <c>invalid_params</c> for a workshared project, <c>declined</c> when the
        /// user answers No, or <c>open_failed</c> when Revit can't read or open the file.
        /// </exception>
        public static JToken Open(UIApplication app, AgentOpenDocument request) {
            var policy = AgentRunService.PolicyInForce();
            AgentPermissions.CheckDocumentOperation(policy, "opening a document", AgentRunService.ReadOnlySetByAdministrator());
            var alreadyOpen = AgentDocuments.Snapshot(app.Application)
                .FirstOrDefault(open => !open.IsLinked && AgentOpenDocument.IsSamePath(open.PathName, request.Path));
            if (alreadyOpen == null)
                RefuseWorkshared(request.Path);
            if (policy == AgentPolicy.Ask && !AgentApproval.ConfirmOpenDocument(app.MainWindowHandle, request.Path))
                throw new AgentException("declined", "The user declined to open the document. Nothing was opened.");
            if (alreadyOpen != null && AgentDocuments.IsSame(app.ActiveUIDocument?.Document, alreadyOpen))
                return AgentContext.Describe(app);
            UIDocument opened;
            try {
                opened = app.OpenAndActivateDocument(request.Path);
            }
            catch (Exception ex) when (IsOpenFailure(ex)) {
                throw new AgentException("open_failed", $"Revit could not open '{request.Path}': {ex.Message}");
            }
            if (alreadyOpen == null)
                AgentSessions.AdoptOpenedDocuments(new[] { opened.Document });
            return AgentContext.Describe(app);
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
            UIApplication app, string noun, string template, string path,
            Func<Autodesk.Revit.ApplicationServices.Application, Document> make) {
            var policy = AgentRunService.PolicyInForce();
            AgentPermissions.CheckDocumentOperation(policy, $"creating a {noun}", AgentRunService.ReadOnlySetByAdministrator());
            if (policy == AgentPolicy.Ask && !AgentApproval.ConfirmNewDocument(app.MainWindowHandle, noun, template, path))
                throw new AgentException("declined", $"The user declined to create the {noun}. Nothing was created.");
            try {
                Save(app.Application, make, path);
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
            AgentSessions.AdoptOpenedDocuments(new[] { opened.Document });
            return AgentContext.Describe(app);
        }

        private static void Save(
            Autodesk.Revit.ApplicationServices.Application application,
            Func<Autodesk.Revit.ApplicationServices.Application, Document> make, string path) {
            var created = make(application);
            try {
                created.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = false });
            }
            catch {
                CloseAfterFailure(created);
                throw;
            }
            if (!created.Close(false))
                throw new AgentException("create_failed",
                    $"Revit saved '{path}' but kept the temporary document open, so it was not opened. Close it in Revit and open the file.");
        }

        private static void CloseAfterFailure(Document document) {
            try {
                if (!document.Close(false))
                    logger.Warn("Revit kept the unsaved new document open after SaveAs failed.");
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not close the unsaved new document after SaveAs failed.");
            }
        }

        private static bool IsOpenFailure(Exception ex) {
            return IsRevitOrFileFailure(ex) || ex is ArgumentException || ex is InvalidOperationException;
        }

        private static bool IsRevitOrFileFailure(Exception ex) {
            return ex is Autodesk.Revit.Exceptions.ApplicationException || ex is IOException || ex is UnauthorizedAccessException;
        }
    }
}
