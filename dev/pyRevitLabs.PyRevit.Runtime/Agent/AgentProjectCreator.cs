using System;
using System.IO;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Creates the project of a <c>create_project</c> request in Revit.
    /// </summary>
    internal static class AgentProjectCreator {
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
        public static JToken Create(UIApplication app, AgentNewProject project) {
            var template = project.ResolveTemplate(app.Application.DefaultProjectTemplate);
            var policy = AgentRunService.PolicyInForce();
            AgentPermissions.CheckNewProject(policy, AgentRunService.ReadOnlySetByAdministrator());
            if (policy == AgentPolicy.Ask && !AgentApproval.ConfirmNewProject(app.MainWindowHandle, template, project.Path))
                throw new AgentException("declined", "The user declined to create the project. Nothing was created.");
            try {
                Save(app.Application, template, project.Path);
            }
            catch (Exception ex) when (IsRevitOrFileFailure(ex)) {
                throw new AgentException("create_failed", $"Revit could not create '{project.Path}': {ex.Message}");
            }
            try {
                app.OpenAndActivateDocument(project.Path);
            }
            catch (Exception ex) when (IsRevitOrFileFailure(ex)) {
                throw new AgentException("create_failed", $"Revit saved '{project.Path}' but could not open it: {ex.Message}");
            }
            AgentSessions.AdoptOpenedDocuments(new[] { app.ActiveUIDocument.Document });
            return AgentContext.Describe(app);
        }

        private static void Save(Autodesk.Revit.ApplicationServices.Application application, string template, string path) {
            var created = application.NewProjectDocument(template);
            try {
                created.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = false });
            }
            catch {
                CloseAfterFailure(created);
                throw;
            }
            if (!created.Close(false))
                throw new AgentException("create_failed",
                    $"Revit saved '{path}' but kept the temporary project open, so it was not opened. Close it in Revit and open the file.");
        }

        private static void CloseAfterFailure(Document document) {
            try {
                if (!document.Close(false))
                    logger.Warn("Revit kept the unsaved new project open after SaveAs failed.");
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not close the unsaved new project after SaveAs failed.");
            }
        }

        private static bool IsRevitOrFileFailure(Exception ex) {
            return ex is Autodesk.Revit.Exceptions.ApplicationException || ex is IOException || ex is UnauthorizedAccessException;
        }
    }
}
