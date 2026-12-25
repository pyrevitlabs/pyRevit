using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Loads and lays out the agent panel's shipped XAML for the tests that render it.
    /// </summary>
    /// <remarks>
    /// The view and string files are copied next to the test assembly under <c>Sources</c>.
    /// WPF needs an STA thread with a dispatcher, which xUnit doesn't provide.
    /// </remarks>
    internal static class AgentPanelRendering {
        /// <summary>
        /// Runs <paramref name="test"/> on a new STA thread, shuts its dispatcher down, and
        /// rethrows what it threw with its original stack.
        /// </summary>
        internal static void RunOnStaThread(Action test) {
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    test();
                }
                catch (Exception exception) {
                    failure = exception;
                }
                finally {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>Parses one of the shipped XAML files.</summary>
        internal static object LoadXaml(string fileName) {
            using (var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Sources", fileName)))
                return XamlReader.Load(stream);
        }

        /// <summary>
        /// The shipped view with the shipped strings merged in and <paramref name="data"/> as its
        /// data context, laid out at <paramref name="size"/> with bindings and templates applied.
        /// </summary>
        internal static FrameworkElement Render(ResourceDictionary strings, object data, Size size) {
            var view = (FrameworkElement)LoadXaml("AgentPanel.View.xaml");
            view.Resources.MergedDictionaries.Add(strings);
            view.DataContext = data;
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            var idle = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => idle.Continue = false));
            Dispatcher.PushFrame(idle);
            return view;
        }

        /// <summary>Every element below <paramref name="parent"/> in the visual tree, depth first.</summary>
        internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent) {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
                var child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }
}
