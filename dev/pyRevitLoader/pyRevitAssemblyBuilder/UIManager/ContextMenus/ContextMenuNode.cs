#nullable enable
using System.Collections.Generic;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// One entry of a right-click menu, described without Revit API types so it can be tested without Revit.
    /// </summary>
    internal abstract class ContextMenuNode
    {
    }

    internal sealed class ContextMenuSeparatorNode : ContextMenuNode
    {
    }

    internal sealed class ContextMenuCommandNode : ContextMenuNode
    {
        public ContextMenuCommandNode(
            string title,
            string className,
            string assemblyPath,
            string? availabilityClassName,
            string toolTip)
        {
            Title = title;
            ClassName = className;
            AssemblyPath = assemblyPath;
            AvailabilityClassName = availabilityClassName;
            ToolTip = toolTip;
        }

        public string Title { get; }
        public string ClassName { get; }
        public string AssemblyPath { get; }

        /// <summary>The class that decides whether the item is shown, or null when it always is.</summary>
        public string? AvailabilityClassName { get; }

        public string ToolTip { get; }
    }

    internal sealed class ContextMenuSubmenuNode : ContextMenuNode
    {
        public ContextMenuSubmenuNode(string title, IReadOnlyList<ContextMenuNode> children)
        {
            Title = title;
            Children = children;
        }

        public string Title { get; }
        public IReadOnlyList<ContextMenuNode> Children { get; }
    }
}
