using System.Collections.Generic;

namespace pyRevitExtensionParser
{
    /// <summary>
    /// Represents a context rule for complex command availability conditions.
    /// </summary>
    /// <remarks>
    /// <para>Context rules support the following types:</para>
    /// <list type="bullet">
    /// <item><description>any - Match if ANY of the items match (OR logic)</description></item>
    /// <item><description>all - Match if ALL items match (AND logic)</description></item>
    /// <item><description>exact - Match if selection exactly matches the items</description></item>
    /// <item><description>not_any - Match if NONE of the items match</description></item>
    /// <item><description>not_all - Match if NOT ALL items match</description></item>
    /// <item><description>not_exact - Match if selection does NOT exactly match</description></item>
    /// </list>
    /// </remarks>
    public class ContextRule
    {
        /// <summary>
        /// The type of rule: any, all, exact, not_any, not_all, not_exact
        /// </summary>
        public string RuleType { get; set; }

        /// <summary>
        /// The list of items (category names, view types, etc.) for this rule
        /// </summary>
        public List<string> Items { get; set; } = new List<string>();

        /// <summary>
        /// Whether this is a NOT rule (inverted logic)
        /// </summary>
        public bool IsNot => RuleType?.StartsWith("not_") == true;

        private string BaseRuleType =>
            IsNot && RuleType.Length > 4 ? RuleType.Substring(4) : RuleType;

        /// <summary>
        /// Gets the separator character for this rule type
        /// </summary>
        public char Separator
        {
            get
            {
                switch (BaseRuleType?.ToLowerInvariant())
                {
                    case "any": return '|';
                    case "exact": return ';';
                    case "all":
                    default: return '&';
                }
            }
        }

        /// <summary>
        /// Converts this rule to the formatted string for runtime consumption.
        /// </summary>
        /// <returns>Formatted rule string like "(item1&amp;item2)" or "!(item1|item2)"</returns>
        public string ToFormattedString()
        {
            if (Items == null || Items.Count == 0)
                return string.Empty;

            var joined = string.Join(Separator.ToString(), Items);
            if (string.Equals(BaseRuleType, "exact", System.StringComparison.OrdinalIgnoreCase)
                && Items.Count == 1)
            {
                joined += Separator;
            }

            var formatted = "(" + joined + ")";

            return IsNot ? "!" + formatted : formatted;
        }
    }

    /// <summary>
    /// Represents a layout directive for controlling component positioning in the UI.
    /// </summary>
    /// <remarks>
    /// <para>Supported directive types:</para>
    /// <list type="bullet">
    /// <item><description>before - Place this component before the target component</description></item>
    /// <item><description>after - Place this component after the target component</description></item>
    /// <item><description>beforeall - Place this component first (before all others)</description></item>
    /// <item><description>afterall - Place this component last (after all others)</description></item>
    /// </list>
    /// <para>Example syntax in bundle.yaml:</para>
    /// <code>
    /// layout:
    ///   - Packages & Tags[before:Modify]
    ///   - Settings[after:Tools]
    ///   - Help[beforeall:]
    ///   - About[afterall:]
    /// </code>
    /// </remarks>
    public class LayoutDirective
    {
        /// <summary>
        /// The type of directive: before, after, beforeall, or afterall
        /// </summary>
        public string DirectiveType { get; set; }

        /// <summary>
        /// The target component name (for before/after directives)
        /// </summary>
        public string Target { get; set; }
    }

    /// <summary>
    /// Represents a layout directive that references an external component (from another extension or native Revit).
    /// These directives cannot be applied at parse time and must be applied after the full UI is built.
    /// </summary>
    /// <remarks>
    /// <para>External layout directives are collected during parsing and applied post-UI-build
    /// using the Revit ribbon API to reorder panels across the already-built UI.</para>
    /// <para>Example: "Packages & Tags[before:Modify]" where "Modify" is a native Revit panel.</para>
    /// </remarks>
    public class ExternalLayoutDirective
    {
        /// <summary>
        /// The name of the tab containing the source component
        /// </summary>
        public string TabName { get; set; }

        /// <summary>
        /// The name of the component (panel) to be moved
        /// </summary>
        public string ComponentName { get; set; }

        /// <summary>
        /// The type of directive: before, after, beforeall, or afterall
        /// </summary>
        public string DirectiveType { get; set; }

        /// <summary>
        /// The target component name (for before/after directives)
        /// </summary>
        public string Target { get; set; }
    }

    /// <summary>
    /// Represents a parsed pyRevit bundle configuration containing all metadata,
    /// layout information, and engine settings for a command or component.
    /// </summary>
    /// <remarks>
    /// <para>A bundle is the fundamental unit of a pyRevit command or component, typically defined
    /// in a bundle.yaml file. It contains all the configuration needed to display and execute
    /// the command within Revit.</para>
    /// <para>This class follows the Builder pattern and is populated by <see cref="BundleYamlParser"/>.</para>
    /// </remarks>
    public class ParsedBundle
    {
        /// <summary>
        /// Gets or sets the ordered list of component names defining the layout sequence.
        /// </summary>
        /// <remarks>
        /// Defines the order in which child components (buttons, panels, etc.) should appear
        /// in the Revit UI. Component names may include custom title syntax.
        /// </remarks>
        /// <example>
        /// <code>
        /// layout_order:
        ///   - Button1
        ///   - Button2[title:Custom Name]
        ///   - Separator
        /// </code>
        /// </example>
        public List<string> LayoutOrder { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the localized titles for this bundle, keyed by language code.
        /// </summary>
        /// <remarks>
        /// Language codes should follow ISO format (e.g., "en_us", "de_de", "fr_fr").
        /// If a specific language is not found, pyRevit falls back to "en_us".
        /// </remarks>
        /// <example>
        /// <code>
        /// titles:
        ///   en_us: "My Command"
        ///   de_de: "Mein Befehl"
        /// </code>
        /// </example>
        public Dictionary<string, string> Titles { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Gets or sets the localized tooltips for this bundle, keyed by language code.
        /// </summary>
        /// <remarks>
        /// Supports multiline tooltips using YAML literal (|-) or folded (>-) syntax.
        /// Tooltips can contain escape sequences like \n for line breaks.
        /// </remarks>
        /// <example>
        /// <code>
        /// tooltips:
        ///   en_us: |-
        ///     This is a multiline tooltip
        ///     with detailed information
        /// </code>
        /// </example>
        public Dictionary<string, string> Tooltips { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Maps component names from layout to their custom display titles.
        /// </summary>
        /// <remarks>
        /// <para>Used when layout items specify custom titles using the syntax:</para>
        /// <code>"Component Name[title:Custom Title]"</code>
        /// <para>This allows overriding the default title for a specific layout instance
        /// without modifying the component's bundle.yaml file.</para>
        /// </remarks>
        /// <example>
        /// For layout item "MyButton[title:Click Me\nNow]", this dictionary would contain:
        /// Key: "MyButton", Value: "Click Me\nNow"
        /// </example>
        public Dictionary<string, string> LayoutItemTitles { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Maps component names to their layout directives for positioning control.
        /// </summary>
        /// <remarks>
        /// <para>Used when layout items specify positioning directives using the syntax:</para>
        /// <code>"Component Name[before:Target]"</code>
        /// <code>"Component Name[after:Target]"</code>
        /// <code>"Component Name[beforeall:]"</code>
        /// <code>"Component Name[afterall:]"</code>
        /// <para>Supports the following directive types: before, after, beforeall, afterall</para>
        /// </remarks>
        /// <example>
        /// For layout item "Packages & Tags[before:Modify]", this dictionary would contain:
        /// Key: "Packages & Tags", Value: new LayoutDirective { DirectiveType = "before", Target = "Modify" }
        /// </example>
        public Dictionary<string, LayoutDirective> LayoutDirectives { get; set; } = new Dictionary<string, LayoutDirective>();

        /// <summary>
        /// Gets or sets the author name or organization for this bundle.
        /// </summary>
        /// <remarks>
        /// Displayed in bundle information and credits. Optional field.
        /// </remarks>
        public string Author { get; set; }

        /// <summary>
        /// Gets or sets the minimum Revit version required to run this bundle.
        /// </summary>
        /// <remarks>
        /// <para>Format: "YYYY" (e.g., "2020", "2021", "2024")</para>
        /// <para>If the current Revit version is lower than specified, the command
        /// will not be loaded or will be disabled.</para>
        /// </remarks>
        /// <example>
        /// <code>min_revit_version: 2023</code>
        /// </example>
        public string MinRevitVersion { get; set; }

        /// <summary>
        /// Gets or sets the maximum Revit version required to run this bundle.
        /// </summary>
        /// <remarks>
        /// <para>Format: "YYYY" (e.g., "2020", "2021", "2024")</para>
        /// <para>If the current Revit version is higher than specified, the command
        /// will not be loaded or will be disabled.</para>
        /// </remarks>
        /// <example>
        /// <code>max_revit_version: 2024</code>
        /// </example>
        public string MaxRevitVersion { get; set; }

        /// <summary>
        /// Gets or sets the context filter determining when this bundle is available.
        /// </summary>
        /// <remarks>
        /// <para>Common values (as string or list items):</para>
        /// <list type="bullet">
        /// <item><description>"zero-doc" - Available when no document is open</description></item>
        /// <item><description>"selection" - Available when elements are selected</description></item>
        /// <item><description>"doc-project" - Available in project documents</description></item>
        /// <item><description>"doc-family" - Available in family editor</description></item>
        /// <item><description>"OST_Walls", "OST_Doors", etc. - Built-in category names</description></item>
        /// <item><description>"active-floor-plan", "active-3d-view", etc. - Active view type conditions</description></item>
        /// <item><description>"active-project-browser", "active-system-browser" - Project/System Browser has focus (read from UIDocument.ActiveView, unlike the other active-* tokens which read ActiveGraphicalView); typically used under not_any to opt out</description></item>
        /// </list>
        /// <para>The context can be specified as:</para>
        /// <list type="bullet">
        /// <item><description>A single string value</description></item>
        /// <item><description>A list of category/condition values (all must match)</description></item>
        /// <item><description>A dictionary with any/all/exact/not_ keys for complex rules</description></item>
        /// </list>
        /// </remarks>
        /// <example>
        /// Simple string:
        /// <code>context: zero-doc</code>
        /// 
        /// List (all must match):
        /// <code>
        /// context:
        ///   - OST_Walls
        ///   - OST_TextNotes
        /// </code>
        /// 
        /// Complex rules:
        /// <code>
        /// context:
        ///   any:
        ///     - OST_Walls
        ///     - OST_Doors
        /// </code>
        /// </example>
        public string Context { get; set; }

        /// <summary>
        /// Gets or sets the list of context items when context is specified as a YAML list.
        /// </summary>
        /// <remarks>
        /// When context is specified as a list in bundle.yaml, items are stored here.
        /// Use <see cref="GetFormattedContext"/> to get the runtime-formatted context string.
        /// </remarks>
        public List<string> ContextItems { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets context rules for complex context specifications using any/all/exact/not_ keys.
        /// </summary>
        /// <remarks>
        /// Stores parsed context rules when using dictionary format:
        /// <code>
        /// context:
        ///   any:
        ///     - OST_Walls
        ///     - OST_Doors
        ///   not_all:
        ///     - OST_TextNotes
        /// </code>
        /// </remarks>
        public List<ContextRule> ContextRules { get; set; } = new List<ContextRule>();

        /// <summary>
        /// Gets the formatted context string for runtime consumption.
        /// </summary>
        /// <returns>
        /// A context string formatted according to pyRevit runtime expectations:
        /// - "(item1&amp;item2)" for ALL conditions (list format)
        /// - "(item1|item2)" for ANY conditions
        /// - "(item1;item2)" for EXACT conditions
        /// - "!(rule)" for NOT conditions
        /// </returns>
        public string GetFormattedContext()
        {
            if ((ContextItems != null && ContextItems.Count > 0)
                || (ContextRules != null && ContextRules.Count > 0))
            {
                var formattedRules = new List<string>();
                if (ContextItems != null && ContextItems.Count > 0)
                {
                    formattedRules.Add("(" + string.Join("&", ContextItems) + ")");
                }

                foreach (var rule in ContextRules)
                {
                    formattedRules.Add(rule.ToFormattedString());
                }

                return string.Join("&", formattedRules);
            }

            if (!string.IsNullOrEmpty(Context))
            {
                if (Context.StartsWith("(") && Context.EndsWith(")"))
                    return Context;
                return "(" + Context + ")";
            }

            return null;
        }

        /// <summary>
        /// Gets or sets the URL hyperlink associated with this bundle.
        /// </summary>
        /// <remarks>
        /// When specified, the command button can display a hyperlink icon or
        /// provide context menu access to open the URL.
        /// </remarks>
        public string Hyperlink { get; set; }

        /// <summary>
        /// Gets or sets the help URL for F1 help support.
        /// </summary>
        /// <remarks>
        /// <para>When specified, pressing F1 while hovering over the button will open this URL
        /// in the default browser. This provides contextual help for the command.</para>
        /// <para>Supports localization through dictionary format (e.g., help_url: {en_us: "url", de_de: "url"}).</para>
        /// <para>Revit will show a tip at the bottom of the tooltip indicating F1 help is available.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// help_url: "https://docs.example.com/my-command"
        /// </code>
        /// </example>
        public string HelpUrl { get; set; }

        /// <summary>
        /// Gets or sets the localized help URLs for this bundle, keyed by language code.
        /// </summary>
        /// <remarks>
        /// <para>Language codes should follow ISO format (e.g., "en_us", "de_de", "fr_fr").</para>
        /// <para>If a specific language is not found, pyRevit falls back to the default HelpUrl.</para>
        /// <para>This is populated when help_url is specified as a dictionary in bundle.yaml.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// help_url:
        ///   en_us: "https://docs.example.com/my-command"
        ///   de_de: "https://docs.example.com/de/my-command"
        /// </code>
        /// </example>
        public Dictionary<string, string> HelpUrls { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Gets or sets the highlight color for this bundle's button.
        /// </summary>
        /// <remarks>
        /// <para>Supported values: color names or hex codes (e.g., "#FF5733")</para>
        /// <para>Used to visually emphasize important or frequently-used commands.</para>
        /// </remarks>
        public string Highlight { get; set; }

        /// <summary>
        /// Gets the keyboard shortcuts requested for this bundle's button.
        /// </summary>
        /// <remarks>
        /// <para>Declared as a list of strings, or a single string, under the "shortcuts" key.</para>
        /// <para>Invalid strings are ignored with a warning. Shortcuts already assigned to another Revit command are skipped at registration time.
        /// </para>
        /// <para>Shortcuts are re-applied on every load: removing one here removes it on the next start, a shortcut the user clears in Revit returns on the next load, and saving shortcuts in Revit makes them permanent.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// shortcuts:
        ///   - ZQ
        ///   - Ctrl+Shift+K
        /// </code>
        /// </example>
        public List<string> Shortcuts { get; } = new List<string>();

        /// <summary>
        /// Gets or sets whether this bundle contains beta tools.
        /// </summary>
        /// <remarks>
        /// <para>When true, indicates that this bundle contains experimental or beta functionality.</para>
        /// <para>Beta tools may be hidden from the UI unless beta mode is enabled in settings.</para>
        /// </remarks>
        public bool IsBeta { get; set; }

        /// <summary>
        /// Gets or sets whether a ribbon button also gets an item in Revit's right-click menu
        /// (<c>context_menu</c> key, Revit 2025 and newer).
        /// </summary>
        public bool InContextMenu { get; set; }

        /// <summary>
        /// Gets or sets the right-click menu flyout the item goes in, or null for a flyout named after
        /// the button's tab. Only meaningful when <see cref="InContextMenu"/> is true.
        /// </summary>
        public string ContextMenuTitle { get; set; }

        /// <summary>
        /// Gets or sets whether this component should appear collapsed by default.
        /// </summary>
        public bool Collapsed { get; set; }

        /// <summary>
        /// Gets or sets whether the buttons of a stack show their text. Defaults to true.
        /// </summary>
        public bool ShowText { get; set; } = true;

        /// <summary>
        /// Gets or sets whether child components without icons should inherit this bundle's icon.
        /// </summary>
        public bool InheritIcon { get; set; } = true;

        /// <summary>
        /// Gets or sets whether this bundle should use large icon presentation in compact UI contexts.
        /// </summary>
        public bool LargeIcon { get; set; }

        /// <summary>
        /// Gets or sets the background color for the panel containing this bundle.
        /// </summary>
        /// <remarks>
        /// Format: Hex color code (e.g., "#BB005591")
        /// Can be specified inline or as part of a background section.
        /// </remarks>
        public string PanelBackground { get; set; }

        /// <summary>
        /// Gets or sets the background color for the title bar of this bundle's panel.
        /// </summary>
        /// <remarks>
        /// Part of multi-line background configuration. Format: Hex color code.
        /// </remarks>
        public string TitleBackground { get; set; }

        /// <summary>
        /// Gets or sets the background color for slideout panels.
        /// </summary>
        /// <remarks>
        /// Used when the bundle creates a slideout or pulldown menu.
        /// Format: Hex color code.
        /// </remarks>
        public string SlideoutBackground { get; set; }

        /// <summary>
        /// Gets or sets the dark theme background color for the panel containing this bundle.
        /// </summary>
        /// <remarks>
        /// Parsed from the <c>background_dark</c> section, which mirrors <c>background</c>.
        /// Falls back to <see cref="PanelBackground"/> when not specified.
        /// </remarks>
        public string DarkPanelBackground { get; set; }

        /// <summary>
        /// Gets or sets the dark theme background color for the title bar of this bundle's panel.
        /// </summary>
        /// <remarks>
        /// Falls back to <see cref="TitleBackground"/> when not specified.
        /// </remarks>
        public string DarkTitleBackground { get; set; }

        /// <summary>
        /// Gets or sets the dark theme background color for slideout panels.
        /// </summary>
        /// <remarks>
        /// Falls back to <see cref="SlideoutBackground"/> when not specified.
        /// </remarks>
        public string DarkSlideoutBackground { get; set; }

        /// <summary>
        /// Gets or sets the engine configuration settings for script execution.
        /// </summary>
        /// <remarks>
        /// <para>Controls how the script engine behaves when executing this command:</para>
        /// <list type="bullet">
        /// <item><description>Threading model (main thread vs. background)</description></item>
        /// <item><description>Engine scope (clean vs. persistent)</description></item>
        /// <item><description>Dynamo-specific settings</description></item>
        /// </list>
        /// </remarks>
        public EngineConfig Engine { get; set; } = new EngineConfig();

        /// <summary>
        /// Gets or sets the path to the compiled assembly for invoke-type commands.
        /// </summary>
        /// <remarks>
        /// <para>Used for commands implemented as compiled .NET assemblies instead of scripts.</para>
        /// <para>The path can be absolute or relative to the bundle directory.</para>
        /// <para>Supports both .dll and .exe files.</para>
        /// </remarks>
        /// <example>
        /// <code>assembly: "bin/MyCommand.dll"</code>
        /// </example>
        public string Assembly { get; set; }

        /// <summary>
        /// Gets or sets the fully-qualified class name containing the IExternalCommand implementation.
        /// </summary>
        /// <remarks>
        /// <para>Required for invoke-type commands. Format: "Namespace.ClassName"</para>
        /// <para>The class must implement Autodesk.Revit.UI.IExternalCommand interface.</para>
        /// </remarks>
        /// <example>
        /// <code>command_class: "MyExtension.Commands.MyCommand"</code>
        /// </example>
        public string CommandClass { get; set; }

        /// <summary>
        /// Gets or sets the fully-qualified class name for command availability checking.
        /// </summary>
        /// <remarks>
        /// <para>Optional. Format: "Namespace.ClassName"</para>
        /// <para>The class must implement Autodesk.Revit.UI.IExternalCommandAvailability interface.</para>
        /// <para>Used to dynamically enable/disable commands based on Revit's current state.</para>
        /// </remarks>
        /// <example>
        /// <code>availability_class: "MyExtension.Availability.MyCommandAvailability"</code>
        /// </example>
        public string AvailabilityClass { get; set; }

        /// <summary>
        /// Gets or sets the list of additional module names to load for this command.
        /// </summary>
        /// <remarks>
        /// <para>Modules are typically .dll files that provide additional functionality.</para>
        /// <para>They are loaded into the script engine's scope before command execution.</para>
        /// <para>Useful for sharing code between multiple commands or loading third-party libraries.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// modules:
        ///   - "MySharedLibrary.dll"
        ///   - "ThirdPartyLib.dll"
        /// </code>
        /// </example>
        public List<string> Modules { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the Revit category names a panel on a native tab is limited to.
        /// </summary>
        /// <remarks>
        /// Only used by panels under a reserved native tab such as <c>Modify.tab</c>. An empty list
        /// means the panel is shown for any selection.
        /// </remarks>
        /// <example>
        /// <code>
        /// categories:
        ///   - Walls
        ///   - Floors
        /// </code>
        /// </example>
        public List<string> Categories { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets whether a tab bundle named after a reserved native Revit tab, such as <c>Modify.tab</c>,
        /// extends that native tab. Defaults to <c>false</c>, which keeps the folder a regular pyRevit tab.
        /// </summary>
        public bool Native { get; set; }

        /// <summary>
        /// Gets or sets the list of members for ComboBox controls.
        /// </summary>
        /// <remarks>
        /// <para>Only applicable for .combobox bundles.</para>
        /// <para>Each member defines an option in the ComboBox dropdown.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// members:
        ///   - id: "one"
        ///     text: "Option One"
        ///   - id: "two"
        ///     text: "Option Two"
        /// </code>
        /// </example>
        public List<ComboBoxMember> Members { get; set; } = new List<ComboBoxMember>();

        /// <summary>
        /// Gets or sets whether a .checkbox bundle starts checked, read from the <c>checked</c> key.
        /// </summary>
        /// <remarks>
        /// The bundle script's <c>__chk_init__</c> handler can override it when the ribbon loads.
        /// </remarks>
        public bool IsChecked { get; set; }

        /// <summary>
        /// Gets or sets template variables for liquid tag substitution.
        /// </summary>
        /// <remarks>
        /// <para>Template variables can be used in child components using the {{variable}} syntax.</para>
        /// <para>Variables defined in parent bundles are passed down to children.</para>
        /// <para>Any top-level key that doesn't match a known property is treated as a template variable.</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// template_test: "My custom value"
        /// author: "John Doe"
        /// docpath: "https://example.com/docs"
        /// </code>
        /// These can be used in child bundles:
        /// <code>
        /// tooltip: "Documentation: {{docpath}}"
        /// authors:
        ///   - "{{author}}"
        /// </code>
        /// </example>
        public Dictionary<string, string> Templates { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Gets or sets the content file path for .content bundles.
        /// </summary>
        /// <remarks>
        /// <para>Used for content-type bundles (.content) that import Revit families (.rfa).</para>
        /// <para>The path can be absolute or relative to the bundle directory.</para>
        /// <para>Relative paths support parent directory navigation (e.g., "..\A.rfa").</para>
        /// </remarks>
        /// <example>
        /// <code>content: "A.rfa"</code>
        /// <code>content: "..\A.rfa"</code>
        /// <code>content: "C:\Families\MyFamily.rfa"</code>
        /// </example>
        public string Content { get; set; }

        /// <summary>
        /// Gets or sets the alternative content file path for .content bundles.
        /// </summary>
        /// <remarks>
        /// <para>Alternative content is loaded when the user invokes the command with CTRL+Click.</para>
        /// <para>The path can be absolute or relative to the bundle directory.</para>
        /// <para>If not specified, defaults to the same file as Content.</para>
        /// </remarks>
        /// <example>
        /// <code>content_alt: "B.rfa"</code>
        /// </example>
        public string ContentAlt { get; set; }
    }
}
