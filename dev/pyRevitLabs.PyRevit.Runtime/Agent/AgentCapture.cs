using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using pyRevitLabs.Json.Linq;

using static PyRevitLabs.PyRevit.Runtime.Agent.AgentUser32;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Serves <c>capture</c>: a PNG of a view, so an agent can check what it built.
    /// </summary>
    /// <remarks>
    /// Three modes:
    /// <list type="bullet">
    /// <item><c>export</c> renders a view through <see cref="Document.ExportImage"/>. It works for any
    /// view of the active document, open or not, and doesn't depend on the Revit window. A view
    /// with an active crop but <c>Annotation Crop</c> off is exported with it on, inside a
    /// rolled-back group, so annotation outside the crop doesn't widen the frame.</item>
    /// <item><c>viewport</c> renders an open view through the same export, cropped to the region
    /// its window shows right now, so the image matches the user's zoom and pan without reading
    /// the screen. The crop happens in a transaction group that is always rolled back. It shows
    /// no selection highlight. It fails with <c>view_too_narrow</c> before touching the model when the
    /// window shows a region more than 4 times taller than wide; use <c>export</c> instead.</item>
    /// <item><c>screen</c> copies the active view's window from the screen: exactly what the user
    /// sees, including selection and temporary hide/isolate. It fails with <c>view_not_active</c>
    /// for any other view, and with <c>view_obscured</c> when another application's window covers
    /// the view, so it never returns that application's pixels, or when the Windows session is
    /// locked or disconnected, so it never returns the lock screen. Revit's own floating windows
    /// over the view are captured as seen.</item>
    /// </list>
    /// The <c>3d</c> view is a temporary view created inside a transaction group that is
    /// always rolled back. It shows model categories only. By default it is isometric, looks from
    /// <c>direction</c>, and has a section box around the requested elements or, by default, the
    /// whole model, so the image frames the building instead of level and grid extents.
    /// <c>eye</c> and <c>target</c> make it a perspective view from that camera instead, without a
    /// section box. <c>section</c> makes it a temporary section or elevation (horizontal normal) or
    /// a plan cut at the origin's height (normal straight down), framed on the same elements.
    /// <c>detail_level</c> and <c>display_style</c> apply to the temporary view and, for named
    /// views in <c>export</c> and <c>viewport</c> modes, to the view for the capture only: a
    /// view template that controls them is detached inside the rolled-back group. In a workshared
    /// model, a view the user doesn't own is duplicated in the group and the copy is changed.
    /// A sheet can be named by its sheet number. A schedule is rendered on a temporary sheet in
    /// the rolled-back group, in <c>export</c> mode only.
    /// A view name shared by several views fails with <c>view_ambiguous</c> listing their ids,
    /// types and, for sheets, numbers, unless <c>screen</c> mode can take the active view among
    /// them. The optional <c>view_type</c>, a <c>ViewType</c> name such as <c>FloorPlan</c>,
    /// keeps only views of that type, so a name shared across types resolves in one call; it is
    /// rejected with <c>invalid_params</c> for <c>active</c> and <c>3d</c>.
    /// Invariant: capturing never leaves a change in the model.
    /// </remarks>
    internal static partial class AgentCapture {
        private const int DefaultWidth = 1280;
        private const int MinWidth = 320;
        private const int MaxWidth = 2400;
        private const int MaxElements = 20000;

        private const double SectionBoxPadding = 2.0;
        private const double DirectionTolerance = 1e-3;
        private const double MinSectionDepth = 1.0;
        private const int DwmaCloaked = 14;
        private const int DwmaExtendedFrameBounds = 9;
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x20;
        private const int WsExLayered = 0x80000;

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        private static readonly Dictionary<string, XYZ> Directions = new Dictionary<string, XYZ>(StringComparer.OrdinalIgnoreCase) {
            ["southeast"] = new XYZ(-1, 1, -1),
            ["southwest"] = new XYZ(1, 1, -1),
            ["northeast"] = new XYZ(-1, -1, -1),
            ["northwest"] = new XYZ(1, -1, -1),
            ["south"] = new XYZ(0, 1, -0.6),
            ["north"] = new XYZ(0, -1, -0.6),
            ["east"] = new XYZ(-1, 0, -0.6),
            ["west"] = new XYZ(1, 0, -0.6),
            ["top"] = new XYZ(0, 0.0001, -1),
        };

        private static readonly Dictionary<string, ViewDetailLevel> DetailLevels = new Dictionary<string, ViewDetailLevel> {
            ["coarse"] = ViewDetailLevel.Coarse,
            ["medium"] = ViewDetailLevel.Medium,
            ["fine"] = ViewDetailLevel.Fine,
        };

        private static readonly Dictionary<string, DisplayStyle> DisplayStyles = new Dictionary<string, DisplayStyle> {
            ["wireframe"] = DisplayStyle.Wireframe,
            ["hidden_line"] = DisplayStyle.HLR,
            ["shaded"] = DisplayStyle.Shading,
            ["shaded_edges"] = DisplayStyle.ShadingWithEdges,
        };

        public sealed class SectionPlane {
            public XYZ Origin;
            public XYZ Normal;
            public double? Depth;

            public bool IsPlan => Math.Abs(Normal.X) < DirectionTolerance && Math.Abs(Normal.Y) < DirectionTolerance;
        }

        public sealed class Request {
            public string View;
            public string ViewType;
            public string Mode;
            public int Width;
            public string Direction;
            public List<ElementId> Elements;
            public string DetailLevel;
            public string DisplayStyle;
            public XYZ Eye;
            public XYZ Target;
            public SectionPlane Section;

            public bool OverridesDisplay => DetailLevel != null || DisplayStyle != null;
        }

        public static Request Parse(JObject parameters) {
            var mode = (AgentParams.Get<string>(parameters, "mode") ?? "export").ToLowerInvariant();
            if (mode != "export" && mode != "viewport" && mode != "screen")
                throw new AgentException("invalid_params", "'mode' must be export, viewport or screen.");

            var width = AgentParams.Get<int?>(parameters, "width") ?? DefaultWidth;
            if (width < MinWidth || width > MaxWidth)
                throw new AgentException("invalid_params", $"'width' must be from {MinWidth} to {MaxWidth} pixels.");
            var direction = AgentParams.Get<string>(parameters, "direction") ?? "southeast";
            if (!Directions.ContainsKey(direction))
                throw new AgentException("invalid_params", "'direction' must be one of: " + string.Join(", ", Directions.Keys) + ".");
            var request = new Request {
                View = string.IsNullOrWhiteSpace(AgentParams.Get<string>(parameters, "view")) ? "active" : AgentParams.Get<string>(parameters, "view").Trim(),
                ViewType = ParseViewType(parameters),
                Mode = mode,
                Width = width,
                Direction = direction,
                Elements = ParseElements(parameters["elements"]),
                DetailLevel = ParseChoice(parameters, "detail_level", DetailLevels.Keys),
                DisplayStyle = ParseChoice(parameters, "display_style", DisplayStyles.Keys),
                Eye = ParsePoint(parameters["eye"], "eye"),
                Target = ParsePoint(parameters["target"], "target"),
                Section = ParseSection(parameters["section"]),
            };
            ValidateCombination(request);
            return request;
        }

        private static string ParseViewType(JObject parameters) {
            var names = Enum.GetNames(typeof(ViewType)).Where(name => name != "Undefined" && name != "Internal").ToList();
            var choice = ParseChoice(parameters, "view_type", names.Select(name => name.ToLowerInvariant()));
            return choice == null ? null : names.First(name => string.Equals(name, choice, StringComparison.OrdinalIgnoreCase));
        }

        private static List<ElementId> ParseElements(JToken token) {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            var ids = token as JArray
                ?? throw new AgentException("invalid_params", "'elements' must be an array of element ids.");
            if (ids.Count > MaxElements)
                throw new AgentException("invalid_params", $"At most {MaxElements} 'elements' per call.");
            return AgentParams.ElementIds(ids, "elements").Select(AgentIds.FromValue).ToList();
        }

        private static void ValidateCombination(Request request) {
            if ((request.Eye == null) != (request.Target == null))
                throw new AgentException("invalid_params", "'eye' and 'target' must be given together.");
            if (request.Eye != null && request.Eye.DistanceTo(request.Target) < DirectionTolerance)
                throw new AgentException("invalid_params", "'eye' and 'target' must be different points.");
            if (request.ViewType != null && (string.Equals(request.View, "active", StringComparison.OrdinalIgnoreCase) || string.Equals(request.View, "3d", StringComparison.OrdinalIgnoreCase)))
                throw new AgentException("invalid_params", "'view_type' needs a view name, sheet number or id, not 'active' or '3d'.");
            if (request.Eye != null && request.Section != null)
                throw new AgentException("invalid_params", "'section' and 'eye'/'target' can't be combined; each defines the camera.");
            if ((request.Eye != null || request.Section != null) && !string.Equals(request.View, "3d", StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", "'eye', 'target' and 'section' need view '3d'.");
            if ((request.Eye != null || request.Section != null) && request.Mode != "export")
                throw new AgentException("invalid_params", "'eye', 'target' and 'section' need mode 'export'.");
            if (request.OverridesDisplay && request.Mode == "screen")
                throw new AgentException("invalid_params", "'detail_level' and 'display_style' don't apply to mode 'screen', which copies the window as it is.");
        }

        private static string ParseChoice(JObject parameters, string name, IEnumerable<string> choices) {
            var token = parameters[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String)
                throw new AgentException("invalid_params", $"'{name}' must be a string.");
            var value = token.Value<string>();
            if (string.IsNullOrWhiteSpace(value))
                return null;
            var normalized = value.Trim().ToLowerInvariant();
            if (!choices.Contains(normalized))
                throw new AgentException("invalid_params", $"'{name}' must be one of: {string.Join(", ", choices)}.");
            return normalized;
        }

        private static XYZ ParsePoint(JToken token, string name) {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            var coordinates = token as JArray;
            if (coordinates == null || coordinates.Count != 3 || !coordinates.All(IsFiniteNumber))
                throw new AgentException("invalid_params", $"'{name}' must be [x, y, z] in feet.");
            return new XYZ(coordinates[0].Value<double>(), coordinates[1].Value<double>(), coordinates[2].Value<double>());
        }

        private static bool IsFiniteNumber(JToken token) {
            if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)
                return false;
            var number = token.Value<double>();
            return !double.IsNaN(number) && !double.IsInfinity(number);
        }

        private static SectionPlane ParseSection(JToken token) {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            var plane = token as JObject
                ?? throw new AgentException("invalid_params", "'section' must be an object with 'origin', 'normal' and optional 'depth'.");
            var origin = ParsePoint(plane["origin"], "section.origin")
                ?? throw new AgentException("invalid_params", "'section.origin' is required.");
            var normal = ParsePoint(plane["normal"], "section.normal")
                ?? throw new AgentException("invalid_params", "'section.normal' is required.");
            if (normal.IsZeroLength())
                throw new AgentException("invalid_params", "'section.normal' must not be a zero vector.");
            normal = normal.Normalize();

            double? depth = null;
            var depthToken = plane["depth"];
            if (depthToken != null && depthToken.Type != JTokenType.Null) {
                if (!IsFiniteNumber(depthToken) || depthToken.Value<double>() <= 0)
                    throw new AgentException("invalid_params", "'section.depth' must be a number greater than zero.");
                depth = depthToken.Value<double>();
            }

            var isHorizontal = Math.Abs(normal.Z) < DirectionTolerance;
            var isPlanDown = Math.Abs(normal.X) < DirectionTolerance && Math.Abs(normal.Y) < DirectionTolerance && normal.Z < 0;
            if (!isHorizontal && !isPlanDown)
                throw new AgentException("invalid_params",
                    "'section.normal' must be horizontal (section or elevation looking along it) or [0, 0, -1] (plan looking down).");
            var snapped = isHorizontal ? new XYZ(normal.X, normal.Y, 0).Normalize() : XYZ.BasisZ.Negate();
            return new SectionPlane { Origin = origin, Normal = snapped, Depth = depth };
        }

        /// <remarks>
        /// Invariant: <paramref name="target"/> must be the active document in every mode. Modes
        /// <c>screen</c> and <c>viewport</c>, and view <c>active</c>, use its window, and
        /// <see cref="Document.ExportImage"/> makes the document it exports from the active one,
        /// so an export from another document would switch the user's window to it.
        /// </remarks>
        public static JToken Capture(UIApplication app, Document target, Request request) {
            var doc = target ?? throw new AgentException("no_active_document", "Revit has no active document.");
            var uidoc = AgentDocuments.ActiveUIDocumentFor(app, doc)
                ?? throw AgentDocuments.NotActive(doc,
                    "capture_view renders only the active document, because Revit switches to any document it renders");
            if (doc.IsModifiable)
                throw AgentException.NotRun($"Another transaction is open in '{doc.Title}'.");

            var directory = AgentPaths.CapturesDir;
            Directory.CreateDirectory(directory);
            var baseName = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);

            var missing = MissingIds(doc, request.Elements);
            string path;
            View captured;
            var annotationClipped = false;
            try {
                if (request.Mode == "screen") {
                    captured = ResolveView(doc, uidoc, request, preferActive: true);
                    if (captured.Id != uidoc.ActiveView.Id)
                        throw new AgentException("view_not_active",
                            $"Mode 'screen' copies the active view's window, and view '{captured.Name}' is not the active view; "
                            + "use mode 'export' or 'viewport', or activate the view.");
                    path = CaptureScreen(uidoc, captured, Path.Combine(directory, baseName + ".png"));
                }
                else if (request.Mode == "viewport") {
                    captured = ResolveView(doc, uidoc, request);
                    path = ExportViewport(uidoc, captured, directory, baseName, request, out annotationClipped);
                }
                else if (string.Equals(request.View, "3d", StringComparison.OrdinalIgnoreCase)) {
                    captured = null;
                    path = ExportTemporary(doc, directory, baseName, request);
                }
                else {
                    captured = ResolveView(doc, uidoc, request);
                    path = ExportWithDisplay(doc, captured, directory, baseName, request, out annotationClipped);
                }
            }
            catch (AgentException ex) when (missing != null) {
                ex.Details["missing_ids"] = missing;
                throw;
            }

            ScaleDown(path, request.Width, out var width, out var height);
            var result = new JObject {
                ["mode"] = request.Mode,
                ["view"] = captured == null
                    ? DescribeTemporary(request)
                    : new JObject {
                        ["id"] = AgentIds.ToValue(captured.Id),
                        ["name"] = captured.Name,
                        ["type"] = captured.ViewType.ToString(),
                    },
                ["path"] = path,
                ["width"] = width,
                ["height"] = height,
                ["image_base64"] = Convert.ToBase64String(File.ReadAllBytes(path)),
            };
            if (annotationClipped)
                result["annotation_clipped"] = true;
            if (request.DetailLevel != null)
                result["detail_level"] = request.DetailLevel;
            if (request.DisplayStyle != null)
                result["display_style"] = request.DisplayStyle;
            if (missing != null)
                result["missing_ids"] = missing;
            return result;
        }

        private static JArray MissingIds(Document doc, List<ElementId> ids) {
            var missing = ids?.Where(id => doc.GetElement(id) == null).Select(AgentIds.ToValue).Distinct().Take(100).ToList();
            return missing?.Count > 0 ? new JArray(missing) : null;
        }

        private static JObject DescribeTemporary(Request request) {
            if (request.Section != null)
                return new JObject {
                    ["name"] = request.Section.IsPlan ? "temporary plan" : "temporary section",
                    ["type"] = request.Section.IsPlan ? "FloorPlan" : "Section",
                    ["origin"] = PointArray(request.Section.Origin),
                    ["normal"] = PointArray(request.Section.Normal),
                };
            if (request.Eye != null)
                return new JObject {
                    ["name"] = "temporary perspective 3D view",
                    ["type"] = "ThreeD",
                    ["eye"] = PointArray(request.Eye),
                    ["target"] = PointArray(request.Target),
                };
            return new JObject { ["name"] = "temporary isometric 3D view", ["type"] = "ThreeD", ["direction"] = request.Direction };
        }

        private static JArray PointArray(XYZ point) => new JArray(point.X, point.Y, point.Z);

        private static View ResolveView(Document doc, UIDocument uidoc, Request request, bool preferActive = false) {
            var selector = request.View;
            if (string.Equals(selector, "active", StringComparison.OrdinalIgnoreCase))
                return uidoc.ActiveView;

            var matches = AgentSelectors.FindView(
                selector,
                id => ViewById(doc, id),
                new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(view => !view.IsTemplate),
                view => view.Name,
                view => (view as ViewSheet)?.SheetNumber,
                view => view.ViewType.ToString(),
                request.ViewType);
            if (matches.Count == 0) {
                var named = long.TryParse(selector, out _) ? $"with id or name '{selector}'" : $"named '{selector}'";
                var ofType = request.ViewType == null ? string.Empty : $" of type {request.ViewType}";
                throw new AgentException("view_not_found", $"No view {named}{ofType}. Use 'active', '3d', a view name, a sheet number or a view id.");
            }
            if (matches.Count > 1 && preferActive && matches.Any(view => view.Id == uidoc.ActiveView.Id))
                return uidoc.ActiveView;
            if (matches.Count > 1) {
                var error = new AgentException("view_ambiguous",
                    $"{matches.Count} views are named '{selector}'; pass the id of the one to capture, or 'view_type' to narrow by type.");
                error.Details["views"] = new JArray(matches.Select(view => new JObject {
                    ["id"] = AgentIds.ToValue(view.Id),
                    ["name"] = view.Name,
                    ["type"] = view.ViewType.ToString(),
                    ["number"] = (view as ViewSheet)?.SheetNumber,
                }));
                throw error;
            }
            return matches[0];
        }

        private static View ViewById(Document doc, long id) {
            try {
                return doc.GetElement(AgentIds.FromValue(id)) is View view && !view.IsTemplate ? view : null;
            }
            catch (OverflowException) {
                return null;
            }
        }

        /// <summary>
        /// The view a capture may change inside its rolled-back group.
        /// </summary>
        /// <remarks>
        /// In a workshared model, editing a view the user doesn't own borrows it from the central
        /// model, and the rollback does not give it back; another user's view fails with an
        /// ownership dialog. Such a view is duplicated inside the group and the copy is changed
        /// instead. The copy doesn't carry the original's temporary hide/isolate, so
        /// <c>viewport</c> refuses such a view while that mode is on.
        /// Invariant: only call inside a transaction of the rolled-back capture group.
        /// </remarks>
        private static View ViewToEdit(Document doc, View view) {
            if (!NeedsCopyToEdit(doc, view))
                return view;
            var option = view.CanViewBeDuplicated(ViewDuplicateOption.WithDetailing)
                ? ViewDuplicateOption.WithDetailing
                : ViewDuplicateOption.Duplicate;
            if (!view.CanViewBeDuplicated(option))
                throw new AgentException("view_not_supported",
                    $"View '{view.Name}' is not yours in this workshared model and can't be duplicated for the capture; "
                    + "use mode 'export' without 'detail_level' and 'display_style'.");
            return (View)doc.GetElement(view.Duplicate(option));
        }

        private static bool NeedsCopyToEdit(Document doc, View view) =>
            doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, view.Id) != CheckoutStatus.OwnedByCurrentUser;

        private static string ExportView(Document doc, View view, string directory, string baseName, int width) {
            if (!view.CanBePrinted)
                throw new AgentException("view_not_supported", $"View '{view.Name}' ({view.ViewType}) can't be exported as an image.");

            var options = new ImageExportOptions {
                ExportRange = ExportRange.SetOfViews,
                FilePath = Path.Combine(directory, baseName),
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
                ImageResolution = ImageResolution.DPI_150,
                ZoomType = ZoomFitType.FitToPage,
                FitDirection = FitDirectionType.Horizontal,
                PixelSize = width,
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });
            doc.ExportImage(options);

            return Directory.GetFiles(directory, baseName + "*.png")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
                ?? throw new AgentException("capture_failed", $"Revit did not write an image for view '{view.Name}'.");
        }

        private static string ExportSchedule(Document doc, ViewSchedule schedule, string directory, string baseName, Request request) {
            if (request.OverridesDisplay)
                throw new AgentException("view_not_supported",
                    $"View '{schedule.Name}' ({schedule.ViewType}) has no detail level or display style.");
#if !(REVIT2021 || REVIT2022)
            if (schedule.Definition.IsFilteredBySheet)
                throw new AgentException("view_not_supported",
                    $"Schedule '{schedule.Name}' is filtered by sheet, so it lists only elements shown on the sheet that hosts it and would be empty on a temporary sheet.");
#endif
            if (doc.IsReadOnly)
                throw new AgentException("document_read_only", "A schedule is captured on a temporary sheet, which a read-only document doesn't allow.");

            return AgentCaptureGroup.Run(doc, "pyRevit Agent schedule sheet", () => {
                var sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                var appearsInSheetList = sheet.get_Parameter(BuiltInParameter.SHEET_SCHEDULED);
                if (appearsInSheetList != null && !appearsInSheetList.IsReadOnly)
                    appearsInSheetList.Set(0);
                ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, XYZ.Zero);
                return sheet;
            }, target => ExportView(doc, target, directory, baseName, request.Width),
                message => $"Schedule '{schedule.Name}' could not be placed on a temporary sheet: {message}");
        }

        private const double CropTolerance = 1e-3;

        /// <summary>
        /// Revit's documented minimum annotation crop offset: 1/8 inch (1/96 ft) in view units (default is 1 inch).
        /// </summary>
        private const double MinAnnotationCropOffsetFeet = 1.0 / 96.0;

        private static string ExportWithDisplay(Document doc, View view, string directory, string baseName, Request request, out bool clipped) {
            clipped = false;
            if (view is ViewSchedule schedule)
                return ExportSchedule(doc, schedule, directory, baseName, request);
            var clipAnnotation = ShowsAnnotationOutsideCrop(doc, view)
                && !(!request.OverridesDisplay && view.IsTemporaryHideIsolateActive() && NeedsCopyToEdit(doc, view));
            if (!request.OverridesDisplay && !clipAnnotation)
                return ExportView(doc, view, directory, baseName, request.Width);
            if (doc.IsReadOnly)
                throw new AgentException("document_read_only", "'detail_level' and 'display_style' change the view temporarily, which a read-only document doesn't allow.");

            var annotationClipped = false;
            var path = AgentCaptureGroup.Run(doc, "pyRevit Agent display override", () => {
                var target = ViewToEdit(doc, view);
                OverrideDisplay(target, request.DetailLevel, request.DisplayStyle);
                if (clipAnnotation) {
                    var hasCrossing = HasAnnotationCrossingCrop(doc, target);
                    annotationClipped = ClipAnnotationToCrop(target) && hasCrossing;
                }
                return target;
            }, target => ExportView(doc, target, directory, baseName, request.Width),
                message => clipAnnotation
                    ? $"View '{view.Name}' could not be exported with its annotation clipped to the crop region: {message}"
                    : $"View '{view.Name}' could not be shown with the requested display settings: {message}");
            clipped = annotationClipped;
            return path;
        }

        /// <summary>
        /// Whether the view has an active crop, lets annotation outside it stay visible, and has
        /// such annotation.
        /// </summary>
        /// <remarks>
        /// Revit frames an exported image on everything the view draws, so annotation beyond the
        /// crop (elevation markers, north arrows, scale bars, tags) leaves a cropped plan small.
        /// The scan is read-only and stops at the first annotation element outside the crop, so
        /// the transaction group is opened only when it can change the image.
        /// </remarks>
        private static bool ShowsAnnotationOutsideCrop(Document doc, View view) {
            if (doc.IsReadOnly || view is ViewSheet || view is View3D || !view.CropBoxActive)
                return false;
            var annotationCrop = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
            if (annotationCrop == null || annotationCrop.AsInteger() != 0)
                return false;
            var crop = view.CropBox;
            return AnyAnnotationInCropPlane(doc, view, (minX, maxX, minY, maxY) =>
                IsOutsideCropXY(minX, maxX, minY, maxY, crop.Min.X, crop.Max.X, crop.Min.Y, crop.Max.Y, CropTolerance));
        }

        /// <summary>
        /// Whether a visible annotation element straddles the edge of the view's current crop
        /// region, which Revit hides entirely once annotation crop is active.
        /// </summary>
        private static bool HasAnnotationCrossingCrop(Document doc, View view) {
            if (view is ViewSheet || view is View3D || !view.CropBoxActive)
                return false;
            var crop = view.CropBox;
            return AnyAnnotationInCropPlane(doc, view, (minX, maxX, minY, maxY) =>
                CrossesCropEdgeXY(minX, minY, maxX, maxY, crop.Min.X, crop.Min.Y, crop.Max.X, crop.Max.Y));
        }

        private static bool AnyAnnotationInCropPlane(Document doc, View view, Func<double, double, double, double, bool> test) {
            var crop = view.CropBox;
            var toCrop = crop.Transform.Inverse;
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()) {
                var category = element.Category;
                if (category == null || category.CategoryType != CategoryType.Annotation)
                    continue;
                var categoryId = AgentIds.ToValue(category.Id);
                if (categoryId == (long)BuiltInCategory.OST_Cameras || categoryId == (long)BuiltInCategory.OST_SectionBox)
                    continue;
                var box = element.get_BoundingBox(view);
                if (box != null && BoxInCropPlane(box, toCrop, test))
                    return true;
            }
            return false;
        }

        private static bool BoxInCropPlane(BoundingBoxXYZ box, Transform toCrop, Func<double, double, double, double, bool> test) {
            var minX = double.MaxValue;
            var maxX = double.MinValue;
            var minY = double.MaxValue;
            var maxY = double.MinValue;
            foreach (var x in new[] { box.Min.X, box.Max.X })
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                    foreach (var z in new[] { box.Min.Z, box.Max.Z }) {
                        var point = toCrop.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z)));
                        minX = Math.Min(minX, point.X);
                        maxX = Math.Max(maxX, point.X);
                        minY = Math.Min(minY, point.Y);
                        maxY = Math.Max(maxY, point.Y);
                    }
            return test(minX, maxX, minY, maxY);
        }

        /// <remarks>
        /// A view template that controls the parameter would keep it read-only, so the template
        /// is detached first. The annotation crop offsets are shrunk to the minimum, because the
        /// defaults (1 inch on paper) still let nearby outside annotation stretch the image.
        /// Only valid inside the rolled-back capture group.
        /// </remarks>
        private static bool ClipAnnotationToCrop(View view) {
            var annotationCrop = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
            if (annotationCrop == null)
                return false;
            if (annotationCrop.IsReadOnly && view.ViewTemplateId != ElementId.InvalidElementId)
                view.ViewTemplateId = ElementId.InvalidElementId;
            if (annotationCrop.IsReadOnly)
                return false;
            annotationCrop.Set(1);
            ShrinkAnnotationCropOffsets(view);
            return true;
        }

        private static void ShrinkAnnotationCropOffsets(View view) {
            var shapes = view.GetCropRegionShapeManager();
            if (shapes == null || !shapes.CanHaveAnnotationCrop)
                return;
            try {
                if (shapes.LeftAnnotationCropOffset > MinAnnotationCropOffsetFeet)
                    shapes.LeftAnnotationCropOffset = MinAnnotationCropOffsetFeet;
                if (shapes.RightAnnotationCropOffset > MinAnnotationCropOffsetFeet)
                    shapes.RightAnnotationCropOffset = MinAnnotationCropOffsetFeet;
                if (shapes.TopAnnotationCropOffset > MinAnnotationCropOffsetFeet)
                    shapes.TopAnnotationCropOffset = MinAnnotationCropOffsetFeet;
                if (shapes.BottomAnnotationCropOffset > MinAnnotationCropOffsetFeet)
                    shapes.BottomAnnotationCropOffset = MinAnnotationCropOffsetFeet;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException) {
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) {
            }
        }

        /// <remarks>
        /// A view template that controls the detail level or display style would reject the change,
        /// so the template is detached first. Only valid inside the rolled-back capture group.
        /// </remarks>
        private static void OverrideDisplay(View view, string detailLevel, string displayStyle) {
            if (detailLevel == null && displayStyle == null)
                return;
            if (view is ViewSheet || view is ViewSchedule)
                throw new AgentException("view_not_supported",
                    $"View '{view.Name}' ({view.ViewType}) has no detail level or display style.");
            if (view.ViewTemplateId != ElementId.InvalidElementId)
                view.ViewTemplateId = ElementId.InvalidElementId;
            ApplyDisplay(view, detailLevel, displayStyle);
        }

        private static void ApplyDisplay(View view, string detailLevel, string displayStyle) {
            if (displayStyle != null)
                view.DisplayStyle = DisplayStyles[displayStyle];
            if (detailLevel != null)
                view.DetailLevel = DetailLevels[detailLevel];
        }

        private static string ExportViewport(UIDocument uidoc, View view, string directory, string baseName, Request request, out bool clipped) {
            clipped = false;
            var doc = uidoc.Document;
            if (view is ViewSheet || view is ViewSchedule || (view is View3D view3D && view3D.IsPerspective))
                throw new AgentException("view_not_supported",
                    $"View '{view.Name}' ({view.ViewType}) can't be cropped to its on-screen region; use mode 'export' or 'screen'.");
            if (doc.IsReadOnly)
                throw new AgentException("document_read_only", "Mode 'viewport' crops the view temporarily, which a read-only document doesn't allow.");
            var uiView = uidoc.GetOpenUIViews().FirstOrDefault(open => open.ViewId == view.Id)
                ?? throw new AgentException("view_not_open", $"View '{view.Name}' is not open in Revit; use mode 'export' or open the view.");

            if (view.IsTemporaryHideIsolateActive() && NeedsCopyToEdit(doc, view))
                throw new AgentException("view_not_supported",
                    $"View '{view.Name}' is not yours in this workshared model, so 'viewport' would crop a copy without its "
                    + "temporary hide/isolate; use mode 'screen' to capture it as shown.");
            var corners = uiView.GetZoomCorners();
            var toCrop = view.CropBox.Transform.Inverse;
            var low = toCrop.OfPoint(corners[0]);
            var high = toCrop.OfPoint(corners[1]);
            var tooNarrow = DescribeTooNarrowViewport(Math.Abs(high.X - low.X), Math.Abs(high.Y - low.Y));
            if (tooNarrow != null)
                throw new AgentException("view_too_narrow", tooNarrow);
            var annotationClipped = false;
            var path = AgentCaptureGroup.Run(doc, "pyRevit Agent crop to viewport", () => {
                var target = ViewToEdit(doc, view);
                OverrideDisplay(target, request.DetailLevel, request.DisplayStyle);
                CropToCorners(target, corners[0], corners[1]);
                ClipDatumsToCrop(doc, target);
                var hasCrossing = HasAnnotationCrossingCrop(doc, target);
                annotationClipped = ClipAnnotationToCrop(target) && hasCrossing;
                return target;
            }, target => ExportView(doc, target, directory, baseName, request.Width),
                message => $"View '{view.Name}' could not be cropped to its on-screen region: {message} Use mode 'export' or 'screen'.");
            clipped = annotationClipped;
            return path;
        }

        /// <remarks>
        /// The zoom corners are model points; the crop box lives in its own coordinate system,
        /// so they are mapped through the inverse of its transform. A scope box or a
        /// non-rectangular crop would override or reject the new box, so both are released
        /// first; the caller's rollback restores them.
        /// </remarks>
        private static void CropToCorners(View view, XYZ first, XYZ second) {
            var scopeBox = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
            if (scopeBox != null && !scopeBox.IsReadOnly && scopeBox.AsElementId() != ElementId.InvalidElementId)
                scopeBox.Set(ElementId.InvalidElementId);
            var shapes = view.GetCropRegionShapeManager();
            if (shapes != null && shapes.ShapeSet)
                shapes.RemoveCropRegionShape();

            var crop = view.CropBox;
            var toCrop = crop.Transform.Inverse;
            var a = toCrop.OfPoint(first);
            var b = toCrop.OfPoint(second);
            view.CropBoxActive = true;
            view.CropBoxVisible = false;
            view.CropBox = new BoundingBoxXYZ {
                Transform = crop.Transform,
                Min = new XYZ(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), crop.Min.Z),
                Max = new XYZ(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), crop.Max.Z),
            };
        }

        /// <remarks>
        /// Grids and levels are drawn to their extents in the view, which neither the crop nor
        /// the annotation crop shortens, and the export frames everything the view draws, so a
        /// datum running past the crop widens the image (pyrevitlabs/pyRevit#4416). Each straight
        /// grid or level the view shows that runs past the crop gets view-specific extents
        /// trimmed to it. Arcs, members of multi-segment grids, 3D views and datums whose extents
        /// Revit refuses to change are left as they are.
        /// Warning: in a workshared model nothing is trimmed. Changing a datum's extents edits
        /// the datum, which borrows it, and the rollback does not give it back; checkout status
        /// read inside a transaction can't rule that out.
        /// Invariant: only call inside a transaction of the rolled-back capture group.
        /// </remarks>
        private static void ClipDatumsToCrop(Document doc, View view) {
            if (doc.IsWorkshared || view is View3D)
                return;
            var crop = view.CropBox;
            var toCrop = crop.Transform.Inverse;
            var shortest = doc.Application.ShortCurveTolerance;
            var datums = new FilteredElementCollector(doc, view.Id)
                .WherePasses(new ElementMulticlassFilter(new List<Type> { typeof(Grid), typeof(Level) }))
                .Cast<DatumPlane>()
                .Where(datum => datum.CanBeVisibleInView(view) && !IsMultiSegmentGridMember(datum))
                .ToList();
            foreach (var datum in datums) {
                try {
                    TrimDatumToCrop(datum, view, toCrop, crop, shortest);
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) {
                }
            }
        }

        private static bool IsMultiSegmentGridMember(DatumPlane datum) =>
            datum is Grid grid && MultiSegmentGrid.GetMultiSegementGridId(grid) != ElementId.InvalidElementId;

        private static void TrimDatumToCrop(DatumPlane datum, View view, Transform toCrop, BoundingBoxXYZ crop, double shortest) {
            var curves = datum.GetCurvesInView(DatumExtentType.ViewSpecific, view);
            if (curves.Count != 1 || !(curves[0] is Line line))
                return;
            var start = line.GetEndPoint(0);
            var finish = line.GetEndPoint(1);
            var a = toCrop.OfPoint(start);
            var b = toCrop.OfPoint(finish);
            if (!ClipSegmentToCropXY(a.X, a.Y, b.X, b.Y, crop.Min.X, crop.Min.Y, crop.Max.X, crop.Max.Y, out var from, out var to))
                return;
            if (from <= 0 && to >= 1)
                return;
            var along = finish - start;
            if ((to - from) * along.GetLength() < shortest)
                return;
            foreach (var end in new[] { DatumEnds.End0, DatumEnds.End1 })
                if (datum.GetDatumExtentTypeInView(end, view) != DatumExtentType.ViewSpecific)
                    datum.SetDatumExtentType(end, view, DatumExtentType.ViewSpecific);
            datum.SetCurveInView(DatumExtentType.ViewSpecific, view,
                Line.CreateBound(start + along.Multiply(from), start + along.Multiply(to)));
        }

        private static string ExportTemporary(Document doc, string directory, string baseName, Request request) {
            if (doc.IsReadOnly)
                throw new AgentException("document_read_only", "A temporary view can't be created in a read-only document.");

            return AgentCaptureGroup.Run(doc, "pyRevit Agent capture view", () => {
                var view = CreateTemporary(doc, request);
                ApplyDisplay(view, request.DetailLevel ?? "medium", request.DisplayStyle ?? "shaded_edges");
                ShowModelOnly(doc, view);
                return view;
            }, target => ExportView(doc, target, directory, baseName, request.Width),
                message => $"The temporary view could not be created: {message}");
        }

        private static View CreateTemporary(Document doc, Request request) {
            if (request.Section == null)
                return CreateTemporary3D(doc, request);
            if (request.Section.IsPlan)
                return CreateTemporaryPlan(doc, request);
            return CreateTemporarySection(doc, request);
        }

        private static ViewFamilyType FindViewType(Document doc, ViewFamily family) =>
            new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(type => type.ViewFamily == family)
            ?? throw new AgentException("view_not_supported", $"The document has no {family} view type.");

        private static View3D CreateTemporary3D(Document doc, Request request) {
            var viewType = FindViewType(doc, ViewFamily.ThreeDimensional);
            if (request.Eye != null) {
                var perspective = View3D.CreatePerspective(doc, viewType.Id);
                perspective.SetOrientation(Orientation(request.Eye, request.Target - request.Eye));
                return perspective;
            }

            var view = View3D.CreateIsometric(doc, viewType.Id);
            var direction = Directions[request.Direction];
            view.SetOrientation(Orientation(direction.Normalize().Negate().Multiply(1000), direction));
            var box = ModelBox(doc, view.Id, request.Elements);
            if (box != null) {
                view.SetSectionBox(box);
                view.IsSectionBoxActive = true;
                HideSectionBox(doc, view);
            }
            return view;
        }

        /// <remarks>
        /// The view looks along <c>Normal</c> from <c>Origin</c>. <c>CreateSection</c> takes the
        /// creation transform's Z axis as the look direction and mirrors it to the viewer-facing
        /// frame Revit reports, so the frame is built with Z along <c>Normal</c> and the visible
        /// slab is Z from 0 (the cut plane) to <c>depth</c>. Passing Z toward the viewer instead
        /// puts the viewer on the far side and the cut plane at the far clip.
        /// </remarks>
        private static ViewSection CreateTemporarySection(Document doc, Request request) {
            var plane = request.Section;
            var transform = Transform.Identity;
            transform.Origin = plane.Origin;
            transform.BasisX = XYZ.BasisZ.CrossProduct(plane.Normal).Normalize();
            transform.BasisY = XYZ.BasisZ;
            transform.BasisZ = plane.Normal;

            var model = ModelBox(doc, null, request.Elements)
                ?? throw new AgentException("capture_failed", "There are no model elements to frame in the section.");
            var toLocal = transform.Inverse;
            var local = Corners(model).Select(toLocal.OfPoint).ToList();
            var depth = plane.Depth ?? Math.Max(MinSectionDepth, local.Max(point => point.Z));
            var box = new BoundingBoxXYZ {
                Transform = transform,
                Min = new XYZ(local.Min(point => point.X), local.Min(point => point.Y), 0),
                Max = new XYZ(local.Max(point => point.X), local.Max(point => point.Y), depth),
            };

            var view = ViewSection.CreateSection(doc, FindViewType(doc, ViewFamily.Section).Id, box);
            view.CropBoxVisible = false;
            return view;
        }

        /// <remarks>
        /// The plan is cut at <c>Origin.Z</c> and looks down for <c>depth</c> feet, on the level
        /// at or below that height (or the lowest level). The view range is expressed relative to
        /// that level, so every clip plane is associated with it.
        /// </remarks>
        private static ViewPlan CreateTemporaryPlan(Document doc, Request request) {
            var plane = request.Section;
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(candidate => candidate.ProjectElevation).ToList();
            var level = levels.LastOrDefault(candidate => candidate.ProjectElevation <= plane.Origin.Z + DirectionTolerance)
                ?? levels.FirstOrDefault()
                ?? throw new AgentException("view_not_supported", "The document has no level to host a plan view.");

            var model = ModelBox(doc, null, request.Elements);
            var depth = plane.Depth ?? Math.Max(MinSectionDepth, model == null ? 0 : plane.Origin.Z - model.Min.Z);
            var cutOffset = plane.Origin.Z - level.ProjectElevation;

            var view = ViewPlan.Create(doc, FindViewType(doc, ViewFamily.FloorPlan).Id, level.Id);
            var range = view.GetViewRange();
            foreach (PlanViewPlane viewPlane in Enum.GetValues(typeof(PlanViewPlane)))
                range.SetLevelId(viewPlane, level.Id);
            range.SetOffset(PlanViewPlane.TopClipPlane, cutOffset);
            range.SetOffset(PlanViewPlane.CutPlane, cutOffset);
            range.SetOffset(PlanViewPlane.BottomClipPlane, cutOffset - depth);
            range.SetOffset(PlanViewPlane.ViewDepthPlane, cutOffset - depth);
            view.SetViewRange(range);

            if (model != null) {
                var crop = view.CropBox;
                crop.Min = new XYZ(model.Min.X, model.Min.Y, crop.Min.Z);
                crop.Max = new XYZ(model.Max.X, model.Max.Y, crop.Max.Z);
                view.CropBox = crop;
                view.CropBoxActive = true;
                view.CropBoxVisible = false;
            }
            return view;
        }

        private static IEnumerable<XYZ> Corners(BoundingBoxXYZ box) {
            foreach (var x in new[] { box.Min.X, box.Max.X })
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                    foreach (var z in new[] { box.Min.Z, box.Max.Z })
                        yield return new XYZ(x, y, z);
        }

        private static void ShowModelOnly(Document doc, View view) {
            foreach (Category category in doc.Settings.Categories) {
                if (category.CategoryType != CategoryType.Model && view.CanCategoryBeHidden(category.Id))
                    view.SetCategoryHidden(category.Id, true);
            }
        }

        private static void HideSectionBox(Document doc, View view) {
            var sectionBoxes = Category.GetCategory(doc, BuiltInCategory.OST_SectionBox);
            if (sectionBoxes != null && view.CanCategoryBeHidden(sectionBoxes.Id))
                view.SetCategoryHidden(sectionBoxes.Id, true);
        }

        private static ViewOrientation3D Orientation(XYZ eye, XYZ direction) {
            var forward = direction.Normalize();
            var right = forward.CrossProduct(XYZ.BasisZ);
            if (right.IsZeroLength())
                right = XYZ.BasisX;
            var up = right.Normalize().CrossProduct(forward).Normalize();
            return new ViewOrientation3D(eye, up, forward);
        }

        /// <remarks>
        /// With no <paramref name="viewId"/> the whole document is scanned, which a view that
        /// doesn't exist yet needs; otherwise only what that view shows counts. The document scan
        /// skips view-specific elements such as detail lines in drafting views, whose coordinates
        /// are not model coordinates and would stretch the frame away from the model.
        /// </remarks>
        private static BoundingBoxXYZ ModelBox(Document doc, ElementId viewId, List<ElementId> ids) {
            IEnumerable<Element> elements = ids != null && ids.Count > 0
                ? ids.Select(doc.GetElement).Where(element => element != null)
                : (viewId == null
                        ? new FilteredElementCollector(doc).WhereElementIsViewIndependent()
                        : new FilteredElementCollector(doc, viewId))
                    .WhereElementIsNotElementType()
                    .Where(element => element.Category != null
                                      && element.Category.CategoryType == CategoryType.Model
                                      && !(element is Level));

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            var any = false;
            foreach (var element in elements) {
                var box = element.get_BoundingBox(null);
                if (box == null)
                    continue;
                any = true;
                minX = Math.Min(minX, box.Min.X);
                minY = Math.Min(minY, box.Min.Y);
                minZ = Math.Min(minZ, box.Min.Z);
                maxX = Math.Max(maxX, box.Max.X);
                maxY = Math.Max(maxY, box.Max.Y);
                maxZ = Math.Max(maxZ, box.Max.Z);
            }
            if (!any)
                return null;
            return new BoundingBoxXYZ {
                Min = new XYZ(minX - SectionBoxPadding, minY - SectionBoxPadding, minZ - SectionBoxPadding),
                Max = new XYZ(maxX + SectionBoxPadding, maxY + SectionBoxPadding, maxZ + SectionBoxPadding),
            };
        }

        private static string CaptureScreen(UIDocument uidoc, View view, string path) {
            var uiView = uidoc.GetOpenUIViews().FirstOrDefault(open => open.ViewId == view.Id)
                ?? throw new AgentException("view_not_open", $"View '{view.Name}' is not open in Revit; use mode 'export' or open the view.");

            uidoc.RefreshActiveView();
            var rectangle = uiView.GetWindowRectangle();
            if (rectangle.Right <= rectangle.Left || rectangle.Bottom <= rectangle.Top)
                throw new AgentException("capture_failed", "The view window has no visible area; is Revit minimized?");

            using (var screen = PhysicalScreen.Enter(uidoc.Application.MainWindowHandle)) {
                var left = screen.X(rectangle.Left);
                var top = screen.Y(rectangle.Top);
                var right = screen.X(rectangle.Right);
                var bottom = screen.Y(rectangle.Bottom);
                void RefuseIfObscured() {
                    if (!AgentDesktopSession.ShowsUserWindows())
                        throw new AgentException("view_obscured",
                            $"The Windows session is locked or disconnected, so a screen capture can't show view '{view.Name}'; "
                            + "use mode 'export' or 'viewport' instead.");
                    if (IsCoveredByOtherProcess(uidoc.Application.MainWindowHandle, left, top, right, bottom))
                        throw new AgentException("view_obscured",
                            $"Another application's window covers view '{view.Name}', so a screen capture would show it "
                            + "instead of the model; use mode 'export', or ask the user to bring Revit to the front.");
                }

                RefuseIfObscured();
                using (var bitmap = new Bitmap(right - left, bottom - top, PixelFormat.Format24bppRgb))
                using (var graphics = Graphics.FromImage(bitmap)) {
                    graphics.CopyFromScreen(left, top, 0, 0, new Size(right - left, bottom - top));
                    RefuseIfObscured();
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
            return path;
        }

        /// <summary>
        /// Switches the calling thread to per-monitor DPI awareness and maps Revit's window
        /// coordinates to physical screen pixels until disposed.
        /// </summary>
        /// <remarks>
        /// Revit is system-DPI aware, so on a monitor scaled differently from the primary one
        /// Windows stretches its window and the Revit API reports coordinates in the stretched,
        /// logical space. Screen copies and <c>WindowFromPoint</c> need physical pixels, or they
        /// read the wrong part of the screen. The mapping is the affine one between the main
        /// window's rectangle measured in both modes, so it holds while Revit sits on one monitor.
        /// Invariant: the thread's previous DPI awareness is restored on dispose; Revit's main
        /// thread must not keep per-monitor awareness after the capture.
        /// On Windows builds without per-thread DPI awareness, coordinates pass through unchanged.
        /// </remarks>
        private sealed class PhysicalScreen : IDisposable {
            private static readonly IntPtr PerMonitorAwareV2 = new IntPtr(-4);

            private readonly IntPtr previousContext;
            private readonly NativeRect logical;
            private readonly NativeRect physical;

            private PhysicalScreen(IntPtr previousContext, NativeRect logical, NativeRect physical) {
                this.previousContext = previousContext;
                this.logical = logical;
                this.physical = physical;
            }

            public static PhysicalScreen Enter(IntPtr mainWindow) {
                GetWindowRect(mainWindow, out var logical);
                IntPtr previous;
                try {
                    previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
                }
                catch (EntryPointNotFoundException) {
                    previous = IntPtr.Zero;
                }
                if (previous == IntPtr.Zero)
                    return new PhysicalScreen(IntPtr.Zero, logical, logical);

                GetWindowRect(mainWindow, out var physical);
                return new PhysicalScreen(previous, logical, physical);
            }

            public int X(int logicalX) =>
                Map(logicalX, logical.Left, logical.Right, physical.Left, physical.Right);

            public int Y(int logicalY) =>
                Map(logicalY, logical.Top, logical.Bottom, physical.Top, physical.Bottom);

            public void Dispose() {
                if (previousContext != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(previousContext);
            }

            private static int Map(int value, int logicalStart, int logicalEnd, int physicalStart, int physicalEnd) {
                var logicalSpan = logicalEnd - logicalStart;
                if (logicalSpan <= 0)
                    return value;
                var scale = (physicalEnd - physicalStart) / (double)logicalSpan;
                return physicalStart + (int)Math.Round((value - logicalStart) * scale);
            }
        }

        /// <summary>
        /// Walks the top-level windows from the top of the z-order down to Revit's main window
        /// and reports whether a visible window of another process overlaps any part of the
        /// rectangle. Windows below Revit's main window are hidden by it.
        /// </summary>
        /// <remarks>
        /// Click-through overlays (layered and transparent, such as the GeForce overlay) don't
        /// count: they span the screen but draw over little or none of it.
        /// </remarks>
        private static bool IsCoveredByOtherProcess(IntPtr mainWindow, int left, int top, int right, int bottom) {
            var revitProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            var covered = false;
            EnumWindows((window, _) => {
                if (window == mainWindow)
                    return false;
                GetWindowThreadProcessId(window, out var owner);
                if (owner == revitProcessId || !IsWindowVisible(window) || IsIconic(window) || IsClickThroughOverlay(window))
                    return true;
                int cloaked;
                if (DwmGetWindowAttribute(window, DwmaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;
                NativeRect bounds;
                if (DwmGetWindowAttribute(window, DwmaExtendedFrameBounds, out bounds, Marshal.SizeOf(typeof(NativeRect))) != 0
                    && !GetWindowRect(window, out bounds))
                    return true;
                if (bounds.Left < right && bounds.Right > left && bounds.Top < bottom && bounds.Bottom > top) {
                    covered = true;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return covered;
        }

        private static bool IsClickThroughOverlay(IntPtr window) {
            var style = GetWindowLong(window, GwlExStyle);
            return (style & WsExLayered) != 0 && (style & WsExTransparent) != 0;
        }

        private static void ScaleDown(string path, int maxWidth, out int width, out int height) {
            using (var original = Image.FromFile(path)) {
                width = original.Width;
                height = original.Height;
                if (original.Width <= maxWidth)
                    return;

                width = maxWidth;
                height = AgentSelectors.ScaledHeight(original.Width, original.Height, maxWidth);
                using (var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb))
                using (var graphics = Graphics.FromImage(scaled)) {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(original, 0, 0, width, height);
                    var scaledPath = path + ".scaled.png";
                    scaled.Save(scaledPath, ImageFormat.Png);
                    original.Dispose();
                    File.Delete(path);
                    File.Move(scaledPath, path);
                }
            }
        }
    }
}
