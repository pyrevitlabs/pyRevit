#nullable enable
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Keeps an icon-only stack item showing its large image whenever something rewrites its icons.
    /// </summary>
    /// <remarks>
    /// Icons are rewritten by theme refreshes, SmartButton scripts and <c>script.toggle_icon</c>, each of
    /// which writes the small bitmap to <c>Image</c>. Listening to the item's own change notifications
    /// covers all of them without depending on the order of <see cref="RibbonThemeRegistry"/> actions.
    /// Invariant: an item has at most one handler, so a reload that reuses the item does not stack them.
    /// </remarks>
    internal static class LargeImageKeeper
    {
        private static readonly ConditionalWeakTable<Autodesk.Windows.RibbonItem, PropertyChangedEventHandler> Handlers =
            new ConditionalWeakTable<Autodesk.Windows.RibbonItem, PropertyChangedEventHandler>();

        /// <summary>
        /// Shows the item's large image now and after every later icon change.
        /// </summary>
        public static void Keep(Autodesk.Windows.RibbonItem item)
        {
            Release(item);
            PropertyChangedEventHandler handler = (sender, args) => UseLargeImage(item);
            Handlers.Add(item, handler);
            item.PropertyChanged += handler;
            UseLargeImage(item);
        }

        /// <summary>
        /// Stops keeping the item's large image.
        /// </summary>
        public static void Release(Autodesk.Windows.RibbonItem item)
        {
            if (!Handlers.TryGetValue(item, out var handler))
                return;

            item.PropertyChanged -= handler;
            Handlers.Remove(item);
        }

        private static void UseLargeImage(Autodesk.Windows.RibbonItem item)
        {
            if (item.LargeImage != null && !ReferenceEquals(item.Image, item.LargeImage))
                item.Image = item.LargeImage;
        }
    }
}
