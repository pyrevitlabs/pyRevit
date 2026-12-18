namespace PyRevitLabs.PyRevit.Renderer {
    /// <summary>
    /// Why a renderer cannot show a browser view.
    ///
    /// The owner needs the reason, not only the fact: an absent Evergreen
    /// runtime is something the user can install, while a broken deployment is
    /// something only a reinstall fixes. Reporting both as "runtime missing"
    /// sends people to install a runtime they already have and hides the real
    /// fault.
    /// </summary>
    public enum RendererFailure {
        /// <summary>The renderer has not failed.</summary>
        None,

        /// <summary>The browser runtime is not installed; installing it fixes this.</summary>
        RuntimeMissing,

        /// <summary>The renderer or one of its dependencies could not be loaded.</summary>
        BrokenDeployment,

        /// <summary>
        /// The runtime is installed but the browser could not be brought up, for
        /// example because a policy disables it or its profile folder cannot be
        /// created. Neither installing the runtime nor reinstalling pyRevit fixes
        /// this; the cause is in the runtime log.
        /// </summary>
        StartupFailed,
    }
}
