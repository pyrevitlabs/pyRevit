#nullable enable
using Autodesk.Revit.UI;
using pyRevitAssemblyBuilder.AssemblyMaker;
using pyRevitExtensionParser;

namespace pyRevitAssemblyBuilder.UIManager.Builders
{
    /// <summary>
    /// Interface for building ribbon panels in Revit.
    /// </summary>
    public interface IPanelBuilder
    {
        /// <summary>
        /// Creates or retrieves a ribbon panel from the specified component.
        /// </summary>
        /// <remarks>
        /// Invariant: the panel is found and created under the component's folder name
        /// (<see cref="ParsedComponent.DisplayName"/>), never under its localized title. The title is
        /// applied afterwards as display text, so the panel id, and with it every control id inside the
        /// panel, is the same in every UI locale and an existing panel is retitled in place when the
        /// locale changes.
        ///
        /// Side effect: a panel it creates is recorded in <see cref="PyRevitPanels"/>, which lets
        /// <see cref="RibbonScanner"/> hide it later. A panel that was already there is not recorded,
        /// because it can belong to another add-in.
        /// </remarks>
        /// <param name="component">The panel component to create.</param>
        /// <param name="tabName">The name of the tab containing this panel.</param>
        /// <returns>The created or existing RibbonPanel.</returns>
        RibbonPanel CreatePanel(ParsedComponent component, string tabName);

        /// <summary>
        /// Applies background colors to a panel based on component settings.
        /// </summary>
        /// <remarks>
        /// Picks the light or dark colors for the active Revit theme and registers the panel with
        /// <see cref="RibbonThemeRegistry"/> so a theme switch repaints it without a session reload.
        /// </remarks>
        /// <param name="revitPanel">The Revit ribbon panel.</param>
        /// <param name="component">The component containing color settings.</param>
        /// <param name="tabName">The name of the tab containing this panel.</param>
        void ApplyPanelBackgroundColors(RibbonPanel revitPanel, ParsedComponent component, string tabName);

        /// <summary>
        /// Applies background colors to an AdWindows panel that was inserted outside the Revit panel API,
        /// such as a panel added to a native tab.
        /// </summary>
        /// <param name="adwPanel">The final AdWindows panel shown in the ribbon.</param>
        /// <param name="component">The component containing color settings.</param>
        /// <param name="tabName">The name of the tab containing this panel.</param>
        void ApplyPanelBackgroundColors(Autodesk.Windows.RibbonPanel adwPanel, ParsedComponent component, string tabName);
    }
}
