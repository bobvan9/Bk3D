// Command registry and the 3D command set, ported from
// app/commands.ts and app/actions.ts (AGPL-3.0-only).

using System.Diagnostics;
using Bk3D.App.Chrome;
using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Platform;
using Bk3D.ThreeD.Render;

namespace Bk3D.App.ThreeD;

internal sealed class ThreeDCommand
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string? Icon { get; init; }
    public string? Shortcut { get; set; }
    public string? Description { get; init; }
    public string Keywords { get; init; } = "";
    public Action? Run { get; init; }
    public Func<bool>? Enabled { get; init; }
    public Func<bool>? Checked { get; init; }
    public bool Hidden { get; init; }
    public bool ReleaseShortcut { get; init; }
}

internal sealed class ThreeDCommandRegistry
{
    private readonly Dictionary<string, ThreeDCommand> map = new(StringComparer.Ordinal);
    private readonly List<ThreeDCommand> order = new();
    private static readonly HashSet<string> NotRepeated = new(StringComparer.Ordinal) { "repeat", "undo", "redo", "redo2", "delete" };

    public event Action? Changed;
    public string? LastRun { get; private set; }

    public void Register(ThreeDCommand c)
    {
        if (!map.ContainsKey(c.Id)) order.Add(c);
        map[c.Id] = c;
    }

    public IReadOnlyList<ThreeDCommand> All => order;
    public ThreeDCommand? Get(string id) => map.TryGetValue(id, out var c) ? c : null;
    public string Label(string id) => Get(id)?.Label ?? id;

    public bool IsEnabled(string id)
    {
        var c = Get(id);
        return c != null && (c.Enabled != null ? c.Enabled() : c.Run != null);
    }

    public bool IsChecked(string id) => Get(id)?.Checked?.Invoke() ?? false;

    public bool Run(string id)
    {
        var c = Get(id);
        if (c == null || (c.Enabled != null && !c.Enabled()) || c.Run == null) return false;
        if (!NotRepeated.Contains(id)) LastRun = id;
        try
        {
            c.Run();
        }
        catch (Exception e)
        {
            AppLog.Warn("3D command failed.", e);
        }
        Changed?.Invoke();
        return true;
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Finds the command bound to a key press (eventShortcut of the browser edition).</summary>
    public ThreeDCommand? Match(Keys keyData)
    {
        if (ModuleShortcuts.TryGetGesture(keyData, out var pressed))
        {
            foreach (var c in order)
                if (c.Shortcut != null && HotkeyGesture.TryParse(c.Shortcut, out var configured) && configured == pressed)
                    return c;
        }
        var key = EventShortcut(keyData);
        if (key == null) return null;
        foreach (var c in order)
            if (c.Shortcut != null && Normalize(c.Shortcut) == key) return c;
        return null;
    }

    public static string? EventShortcut(Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return null;
        var ctrl = (keyData & Keys.Control) != 0;
        var alt = (keyData & Keys.Alt) != 0;
        var shift = (keyData & Keys.Shift) != 0;
        string? k = code switch
        {
            Keys.Space => "space",
            Keys.Return => "enter",
            Keys.Escape => "escape",
            Keys.Delete => "delete",
            Keys.Back => "backspace",
            Keys.F1 => "f1",
            Keys.Oemplus or Keys.Add => "+",
            Keys.OemMinus or Keys.Subtract => "-",
            Keys.D0 or Keys.NumPad0 => "0",
            Keys.D1 or Keys.NumPad1 => "1",
            Keys.D2 or Keys.NumPad2 => "2",
            Keys.D3 or Keys.NumPad3 => "3",
            Keys.D4 or Keys.NumPad4 => "4",
            Keys.D5 or Keys.NumPad5 => "5",
            Keys.D6 or Keys.NumPad6 => "6",
            Keys.D7 or Keys.NumPad7 => "7",
            Keys.D8 or Keys.NumPad8 => "8",
            Keys.D9 or Keys.NumPad9 => "9",
            Keys.OemQuestion => shift ? "?" : "/",
            Keys.OemPeriod => ".",
            Keys.Oemcomma => ",",
            _ => null,
        };
        if (k == null)
        {
            if (code is >= Keys.A and <= Keys.Z) k = ((char)('a' + (code - Keys.A))).ToString();
            else if (code is >= Keys.F1 and <= Keys.F24) k = "f" + ((int)code - (int)Keys.F1 + 1);
            else return null;
        }
        return $"{(ctrl ? "C" : "")}{(alt ? "A" : "")}{(shift ? "S" : "")}:{k}";
    }

    public static string Normalize(string s)
    {
        var parts = s.Split('+');
        // "Shift+?" and the like keep a trailing empty part when split; the key is the last non-empty token.
        var key = parts[^1];
        var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var p = parts[i];
            if (p.Length == 0 && i == parts.Length - 2 && key.Length == 0) continue;
            mods.Add(p.ToLowerInvariant());
        }
        if (key.Length == 0 && parts.Length > 1) key = "+";
        var ctrl = mods.Contains("ctrl") || mods.Contains("control");
        return $"{(ctrl ? "C" : "")}{(mods.Contains("alt") ? "A" : "")}{(mods.Contains("shift") ? "S" : "")}:{key.ToLowerInvariant()}";
    }

    public static string FormatShortcut(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("Control+", "Ctrl+");
    }

    /// <summary>Command search (the box in shell.ts and the command palette).</summary>
    public List<ThreeDCommand> Search(string q)
    {
        var s = q.Trim().ToLowerInvariant();
        if (s.Length == 0) return new();
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<(ThreeDCommand C, int Score, string Label)>();
        foreach (var c in order)
        {
            if (c.Hidden) continue;
            var hay = (c.Label + " " + Loc.T(c.Label) + " " + c.Keywords + " " + (c.Description ?? "") + " " + Loc.T(c.Description ?? "")).ToLowerInvariant();
            if (!words.All(w => hay.Contains(w))) continue;
            var shown = Loc.T(c.Label);
            var label = shown.ToLowerInvariant();
            var raw = c.Label.ToLowerInvariant();
            var score = label.StartsWith(s, StringComparison.Ordinal) || raw.StartsWith(s, StringComparison.Ordinal) ? 0
                : label.Contains(s) || raw.Contains(s) ? 1 : 2;
            hits.Add((c, score, shown));
        }
        return hits
            .OrderBy(h => h.Score)
            .ThenBy(h => h.Label, StringComparer.OrdinalIgnoreCase)
            .Select(h => h.C)
            .Take(12)
            .ToList();
    }
}

internal sealed partial class ThreeDWorkspace
{
    private ThreeDCommandRegistry _commands = null!;

    internal static string ThreeDIcon(string name) => "3d:" + name;

    private void RegisterCommands()
    {
        _commands = new ThreeDCommandRegistry();

        void Cmd(string id, string label, Action? run, string? icon = null, string? shortcut = null, string? desc = null,
            string keywords = "", Func<bool>? enabled = null, Func<bool>? isChecked = null, bool hidden = false, bool release = false)
        {
            _commands.Register(new ThreeDCommand
            {
                Id = id, Label = label, Icon = icon == null ? null : ThreeDIcon(icon), Shortcut = shortcut,
                Description = desc, Keywords = keywords, Run = run, Enabled = enabled, Checked = isChecked,
                Hidden = hidden, ReleaseShortcut = release,
            });
        }

        bool In3d() => true;

        void ViewCmd(string name, string label, string icon, string? shortcut = null)
        {
            var id = "view" + char.ToUpperInvariant(name[0]) + name[1..];
            var shown = Loc.IsZh
                ? name switch
                {
                    "front" => "前视",
                    "back" => "后视",
                    "left" => "左视",
                    "right" => "右视",
                    "top" => "上视",
                    "bottom" => "下视",
                    "isometric" => "等轴测",
                    "trimetric" => "三轴测",
                    "dimetric" => "二轴测",
                    _ => label,
                }
                : label;
            Cmd(id, shown, () => _viewport.SetView(name), icon, shortcut, null, "view orientation standard", In3d);
        }

        void StyleCmd(string s, string label, string icon)
        {
            Cmd("style:" + s, label, () =>
            {
                _viewport.Renderer.DisplayStyle = s;
                _viewport.Renderer.RequestRender();
                _commands.NotifyChanged();
            }, icon, null, null, "display style render", In3d, () => _viewport.Renderer.DisplayStyle == s);
        }

        void ToggleCmd(string id, string label, Func<bool> get, Action<bool> set, string? desc = null)
        {
            Cmd(id, label, () =>
            {
                set(!get());
                SaveSettings();
            }, null, null, desc, "show hide visibility", null, get);
        }

        // ---- file ----
        Cmd("open", "Open", () => { _ = OpenFromDeviceAsync(); }, "open", "Ctrl+O",
            "Open a part file, or a STEP, IGES, SolidWorks, Parasolid or STL file",
            "file step stp igs iges sldprt solidworks x_t parasolid stl");
        Cmd("closePart", "Close Part", ClosePart, "close", null,
            "Close the current part and return to the start screen.", "close file part",
            enabled: () => _windows.Count > 1 || !_start.Visible);
        Cmd("save", "Save", () => { _ = SaveAsync(); }, "save", "Ctrl+S", "Save the part.");
        Cmd("saveAs", "Save As...", () => { _ = SaveAsAsync(); }, "save", "Ctrl+Shift+S");
        Cmd("downloadPart", "Download Part File", () => { _ = ExportAsAsync("part"); }, "download", null,
            "Download the part file to this device.");
        Cmd("exportStep", "Export STEP...", () => { _ = ExportAsAsync("step"); }, "export", null,
            "Export the solid as a STEP file.", "stp export cad", enabled: () => _session.Bbox != null);
        Cmd("exportIges", "Export IGES...", () => { _ = ExportAsAsync("iges"); }, "export", null,
            "Export the solid as an IGES file (trimmed NURBS surfaces).", "igs iges export cad surfaces",
            enabled: () => _session.Bbox != null);
        Cmd("exportStl", "Export STL...", () => { _ = ExportAsAsync("stl"); }, "export", null,
            "Export the solid as an STL mesh for 3D printing.", "3d print mesh", enabled: () => _session.Bbox != null);
        Cmd("importStep", "Import...", () => { _ = ImportAsync(); }, "import", null,
            "Insert a STEP or IGES file, a SolidWorks part, a Parasolid file or an STL file, as a body.",
            "stp step igs iges sldprt solidworks x_t parasolid stl import");
        Cmd("rename", "Rename Part...", () => { _ = RenameAsync(); }, "edit");
        Cmd("properties", "Part Properties...", () => { _ = PropertiesAsync(); }, "part", null, "Name, units and precision.", "units decimals");

        // ---- edit ----
        Cmd("undo", "Undo", () =>
        {
            CloseAllPanels();
            if (_session.Store.CanUndo) _session.Store.Undo();
        }, "undo", "Ctrl+Z", enabled: () => _session.Store.CanUndo);
        Cmd("redo", "Redo", () =>
        {
            if (_session.Store.CanRedo) _session.Store.Redo();
        }, "redo", "Ctrl+Y", enabled: () => _session.Store.CanRedo);
        Cmd("redo2", "Redo", () =>
        {
            if (_session.Store.CanRedo) _session.Store.Redo();
        }, null, "Ctrl+Shift+Z", hidden: true, enabled: () => _session.Store.CanRedo);
        Cmd("rebuild", "Rebuild", () => RebuildNow(), "rebuild", "Ctrl+B", "Rebuild the model.");
        Cmd("forceRebuild", "Force Rebuild", () => RebuildNow(), "rebuild", "Control+Q",
            "Rebuild the model from scratch.");
        Cmd("centerOrigin", "Center at Origin", CenterAtOrigin, "centerOrigin", null,
            "Move the part so the center of its bounding box is at the world origin.",
            "center origin move translate middle", enabled: () => _session.Bbox != null);
        Cmd("alignToXy", "Align to XY Plane", () => OpenPanel(new AlignPanel(this)), "alignToXy", null,
            "Select a planar face and rotate the part so that the face is parallel to the XY plane.",
            "align rotate xy plane face parallel orientation", enabled: () => _session.Bbox != null);
        Cmd("rotateZ", "Rotate About Z Axis", () => OpenPanel(new RotateZPanel(this)), "rotate", null,
            "Rotate the whole part about the Z axis by an angle you enter.",
            "rotate z axis angle turn spin orientation", enabled: () => _session.Bbox != null);
        Cmd("scaleUp", "Magnify ×25.4", () => ScaleByFactor(PartTransform.InchToMillimetre,
                "Magnify ×25.4", "Enlarged the part 25.4 times (inch to millimetre)."), "scaleUp", null,
            "Enlarge the whole part 25.4 times (inch to millimetre), about the world origin.",
            "scale magnify enlarge 25.4 inch mm imperial metric convert unit", enabled: () => _session.Bbox != null);
        Cmd("scaleDown", "Shrink ÷25.4", () => ScaleByFactor(1 / PartTransform.InchToMillimetre,
                "Shrink ÷25.4", "Shrunk the part 25.4 times (millimetre to inch)."), "scaleDown", null,
            "Shrink the whole part 25.4 times (millimetre to inch), about the world origin.",
            "scale shrink reduce 25.4 inch mm imperial metric convert unit", enabled: () => _session.Bbox != null);
        Cmd("scaleRatio", "Scale by Ratio", () => OpenPanel(new ScalePanel(this)), "scale", null,
            "Scale the whole part uniformly by a ratio you enter.",
            "scale ratio factor resize enlarge shrink size", enabled: () => _session.Bbox != null);
        Cmd("repeat", "Repeat Last Command", () =>
        {
            if (_commands.LastRun is { } last) _commands.Run(last);
        }, null, "Enter", hidden: true,
            enabled: () => _commands.LastRun != null && _panel == null && _panel2 == null && _commands.Get(_commands.LastRun) != null && !_commands.IsChecked(_commands.LastRun));
        Cmd("material", "Edit Material...", () => { _ = MaterialAsync(); }, "material", null, null, "density steel aluminum");
        Cmd("appearance", "Appearance...", () => { _ = AppearanceAsync(); }, "appearance", null, null, "color colour");
        Cmd("options", "Options...", () => { _ = OptionsAsync(); }, "settings", null, null, "settings preferences theme");

        // ---- datum ----
        Cmd("datumPlane", "Datum Plane", () => OpenPanel(new DatumPlanePanel(this)), "datumPlane", null,
            "Create a datum plane through three points, a point parallel to a plane, an axis at an angle to a plane, or an axis and a point.",
            "datum datum plane reference plane 基准面 基准 三点 平行 角度 轴 点",
            enabled: () => _session.Bbox != null && In3d());
        Cmd("datumAxis", "Datum Axis", () => OpenPanel(new DatumAxisPanel(this)), "datumAxis", null,
            "Create a datum axis along the centre of a cylindrical or arc face.",
            "datum datum axis reference 基准轴 基准 圆柱 弧面 中心轴",
            enabled: () => _session.Bbox != null && In3d());
        Cmd("datumPoint", "Datum Point", () => OpenPanel(new DatumPointPanel(this)), "datumPoint", null,
            "Create a datum point at a picked point on the model.",
            "datum datum point reference 基准点 基准 点",
            enabled: () => _session.Bbox != null && In3d());
        Cmd("datumDefault", "Default Datums", CreateDefaultDatums, "datumDefault", null,
            "Create the three origin datum planes (X-Y, Y-Z, X-Z) and the three datum axes through the origin (X, Y, Z) in one click.",
            "datum default origin 默认 基准 原点 坐标面 坐标轴 X Y Z",
            enabled: () => _session.Bbox != null && In3d());

        // ---- evaluate ----
        Cmd("measure", "Measure", () => OpenPanel(new MeasurePanel(this)), "measure", null,
            "Measure distances, lengths, angles and areas.", "distance length angle area",
            enabled: () => _session.Bbox != null && In3d());
        Cmd("quickMeasure", "Quick Measure", () => OpenPanel(new QuickMeasurePanel(this)), "quickMeasure", null,
            "Measure the part's length, width, height, volume and weight in one click.",
            "measure dimensions size bounding box volume weight mass",
            enabled: () => _session.Bbox != null);
        Cmd("envelopeBox", "Envelope Box", () =>
        {
            _session.Store.Change(Loc.T("Envelope Box"), doc => doc.EnvelopeBox = !doc.EnvelopeBox, reason: "annotation");
        }, "envelopeBox", null,
            "Show or hide the part's bounding envelope and overall dimensions.",
            "envelope bounding box overall size dimensions length width height",
            enabled: () => _session.Bbox != null, isChecked: () => _session.Store.Doc.EnvelopeBox);
        void MeasureToolCmd(string id, MeasureTool tool, string desc, string keywords) =>
            Cmd(id, MeasureToolInfo.Title(tool), () => OpenPanel(new MeasureToolPanel(this, tool)), MeasureToolInfo.Icon(tool), null,
                desc, keywords, enabled: () => _session.Bbox != null && In3d());
        MeasureToolCmd("measurePointToPoint", MeasureTool.PointToPoint,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance point point vertex vertices adaptive");
        MeasureToolCmd("measurePointToLine", MeasureTool.PointToLine,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance point line vertex edge adaptive");
        MeasureToolCmd("measurePointToFace", MeasureTool.PointToFace,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance point face vertex planar adaptive");
        MeasureToolCmd("measureLineToLine", MeasureTool.LineToLine,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance angle line edge adaptive");
        MeasureToolCmd("measureLineToFace", MeasureTool.LineToFace,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance angle line edge face planar adaptive");
        MeasureToolCmd("measureFaceToFace", MeasureTool.FaceToFace,
            "Measure two picks of any kind: point to point, point to line, point to face, line to line, line to face or face to face.",
            "measure distance angle face planar adaptive");
        MeasureToolCmd("measureRadius", MeasureTool.Radius,
            "Measure the radius of a circular edge, cylinder or sphere.", "radius circle arc cylinder sphere round");
        MeasureToolCmd("measureDiameter", MeasureTool.Diameter,
            "Measure the diameter of a circular edge, cylinder or sphere.", "diameter circle arc cylinder sphere round");
        MeasureToolCmd("measureAngle", MeasureTool.Angle,
            "Measure the angle between two line edges, two planar faces, or an edge and a planar face.", "angle line edge face planar");
        Cmd("massProperties", "Mass Properties", () => { _ = MassPropertiesAsync(); }, "massProperties", null,
            "Volume, mass, centre of mass and inertia.", "volume weight inertia center of mass", enabled: () => _session.Bbox != null);
        Cmd("sectionView", "Section View", () =>
        {
            var r = _viewport.Renderer;
            if (r.HasSection)
            {
                // The section window is pinned to the upper slot; closing it drops the cut with it.
                if (_panel is SectionPanel) ClosePanel(false);
                r.ClearSections();
                ForgetSectionDimensions();
                SyncSectionState();
                r.RequestRender();
                return;
            }
            OpenPanel(new SectionPanel(this));
        }, "sectionView", null, "Show or hide the section cut. The section stays active while you use other commands.", "cut clip", enabled: In3d, isChecked: () => _viewport.Renderer.HasSection);

        // ---- view ----
        Cmd("zoomFit", "Zoom to Fit", () => _viewport.ZoomToFit(), "zoomFit", "F");
        Cmd("zoomIn", "Zoom In", () => _viewport.ZoomBy(0.8), "zoomIn", "Shift+Z");
        Cmd("zoomOut", "Zoom Out", () => _viewport.ZoomBy(1.25), "zoomOut", "Z");
        Cmd("previousView", "Previous View", () => _viewport.PreviousView(), "previousView", null, enabled: In3d);
        ViewCmd("front", "Front", "viewFront", "Ctrl+1");
        ViewCmd("back", "Back", "viewBack", "Ctrl+2");
        ViewCmd("left", "Left", "viewLeft", "Ctrl+3");
        ViewCmd("right", "Right", "viewRight", "Ctrl+4");
        ViewCmd("top", "Top", "viewTop", "Ctrl+5");
        ViewCmd("bottom", "Bottom", "viewBottom", "Ctrl+6");
        ViewCmd("isometric", "Isometric", "viewIso", "Ctrl+7");
        ViewCmd("trimetric", "Trimetric", "viewIso");
        ViewCmd("dimetric", "Dimetric", "viewIso");
        Cmd("normalTo", "Normal To", () =>
        {
            var r = SelectedPlaneRef();
            var fr = FrameOfPlane(r);
            if (fr != null) _viewport.NormalTo(fr.Value);
            else SetStatus("Select a plane or planar face first.", true);
        }, "normalTo", "Ctrl+8", "Look straight at the selected plane or planar face.", enabled: In3d);
        Cmd("viewOrientation", "View Orientation", () => OpenViewMenu(), "viewOrientation", "Space", enabled: In3d);
        Cmd("displayStyle", "Display Style", () => CycleDisplayStyle(), "shadedEdges", enabled: In3d);
        Cmd("toggleVisibility", "Hide/Show Items", () => OpenVisibilityMenu(), "eye", enabled: In3d);
        StyleCmd(DisplayStyles.ShadedEdges, "Shaded With Edges", "shadedEdges");
        StyleCmd(DisplayStyles.Shaded, "Shaded", "shaded");
        StyleCmd(DisplayStyles.HiddenRemoved, "Hidden Lines Removed", "hiddenRemoved");
        StyleCmd(DisplayStyles.HiddenVisible, "Hidden Lines Visible", "hiddenVisible");
        StyleCmd(DisplayStyles.Wireframe, "Wireframe", "wireframe");
        Cmd("perspective", "Perspective", () =>
        {
            _viewport.TogglePerspective();
            _commands.NotifyChanged();
        }, "perspective", enabled: In3d, isChecked: () => !_viewport.Camera.Ortho);
        ToggleCmd("showPlanes", "Planes", () => _viewport.ShowPlanes, v => ChangeSettings(s => s with { ShowPlanes = v }));
        ToggleCmd("showOrigin", "Origins", () => _viewport.ShowOrigin, v => ChangeSettings(s => s with { ShowOrigin = v }));
        ToggleCmd("showPmi", "PMI", () => _viewport.ShowPmi, v => ChangeSettings(s => s with { ShowPmi = v }),
            "Show or hide graphical PMI annotations (dimensions, tolerances and text).");
        Cmd("theme:system", "System Theme", () => SetThemeChoice("system"), "system", isChecked: () => Theme.GetThemeChoice() == "system");
        Cmd("theme:light", "Light Theme", () => SetThemeChoice("light"), "light", isChecked: () => Theme.GetThemeChoice() == "light");
        Cmd("theme:dark", "Dark Theme", () => SetThemeChoice("dark"), "dark", isChecked: () => Theme.GetThemeChoice() == "dark");
        // ---- assembly ----
        Cmd("assemblyOpenPart", "Open Part", () =>
        {
            if (SelectedAssemblyNode() is { } node) _ = OpenComponentAsync(node);
        }, "part", null, "Open the selected component as its own part.", "component assembly open part separate",
            enabled: () => _assembly != null && SelectedAssemblyNode() is { HasAnyGeometry: true });
        Cmd("assemblyToggleVisible", "Show/Hide Component", () =>
        {
            if (SelectedAssemblyNode() is { } node) _tree?.ToggleVisible(node);
        }, "eye", null, "Show or hide the selected component in the view.", "component assembly visibility show hide",
            enabled: () => _assembly != null && SelectedAssemblyNode() != null);
        Cmd("assemblyShowAll", "Show All Components", () => _tree?.ShowAll(), "assembly", null,
            "Show every component of the assembly again.", "component assembly visibility show all",
            enabled: () => _assembly != null && _hiddenLeaves.Count > 0);
        Cmd("assemblyExpandAll", "Expand All", () => _tree?.ExpandAll(), "chevronDown", null,
            "Expand every subassembly in the tree.", "assembly tree expand all",
            enabled: () => _assembly != null && _tree?.HasCollapsed == true);
        Cmd("assemblyCollapseAll", "Collapse All", () => _tree?.CollapseAll(), "chevronRight", null,
            "Collapse every subassembly in the tree.", "assembly tree collapse all",
            enabled: () => _assembly != null && _tree?.HasExpanded == true);
        Cmd("assemblyBack", "Back to Assembly", ReturnToAssembly, "chevronLeft", null,
            "Return from the separate part to the assembly.", "assembly back return component",
            enabled: () => ParentWindow != null);
        // ---- help ----
        Cmd("shortcuts", "Keyboard Shortcuts", ShowShortcuts, "keyboard", "Shift+?");
        Cmd("shortcutsF1", "Keyboard Shortcuts", ShowShortcuts, null, "F1", hidden: true);
        Cmd("checkUpdates", "Check for updates...", () =>
        {
            if (_host.HostForm is { IsDisposed: false } owner) _ = UpdateService.CheckNowAsync(owner);
        }, "info", null, null, "update version");
        Cmd("about", "About 3D", ShowAbout, "info");
        ApplyCommandShortcuts();
    }

    private void ApplyCommandShortcuts()
    {
        if (_commands == null) return;
        void Set(string id, ModuleShortcutAction action)
        {
            if (_commands.Get(id) is { } command)
                command.Shortcut = _shortcuts[action].Format();
        }
        Set("undo", ModuleShortcutAction.Undo);
        Set("redo", ModuleShortcutAction.Redo);
        Set("save", ModuleShortcutAction.Save);
        Set("saveAs", ModuleShortcutAction.SaveAs);
        if (_commands.Get("redo2") is { } redo2)
        {
            var legacy = new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModShift, 0x5A);
            var redoIsDefault = _shortcuts[ModuleShortcutAction.Redo] ==
                                ModuleShortcuts.Default(ModuleKind.ThreeD, ModuleShortcutAction.Redo);
            redo2.Shortcut = redoIsDefault && _shortcuts.Values.All(g => g != legacy) ? "Ctrl+Shift+Z" : null;
        }
    }

    // ---- shared plane helpers ----

    private void CenterAtOrigin()
    {
        if (_session.Bbox is not { } b) return;
        var delta = new Vec3(
            -(b.Min.X + b.Max.X) / 2,
            -(b.Min.Y + b.Max.Y) / 2,
            -(b.Min.Z + b.Max.Z) / 2);
        if (Math.Abs(delta.X) < 1e-9 && Math.Abs(delta.Y) < 1e-9 && Math.Abs(delta.Z) < 1e-9)
        {
            SetStatus(Loc.T("The part is already centered on the origin."), true);
            return;
        }
        _session.Store.Change(Loc.T("Center at Origin"), doc => PartTransform.TranslatePart(doc, delta));
        _viewport.ZoomToFit();
        SetStatus(Loc.T("Moved the part center to the origin."), true);
    }

    /// <summary>One click for the base reference set: the three origin planes (X-Y, Y-Z, X-Z) and
    /// the three axes through the origin (X, Y, Z). Whatever the document already carries is left
    /// alone, so pressing it again adds nothing.</summary>
    private void CreateDefaultDatums()
    {
        var missing = DefaultDatums.Missing(_session.Store.Doc.Datums);
        if (missing.Count == 0)
        {
            SetStatus(Loc.T("The default datum planes and axes are already there."), true);
            return;
        }
        var planes = missing.Count(d => d.Kind == DatumKind.Plane);
        var axes = missing.Count(d => d.Kind == DatumKind.Axis);
        _session.Store.Change(Loc.T("Default Datums"), doc =>
        {
            var occupied = new HashSet<string>(doc.Features.Select(f => f.Id));
            if (doc.Datums != null)
                foreach (var d in doc.Datums) occupied.Add(d.Id);
            doc.Datums ??= new List<DatumEntity>();
            foreach (var m in missing)
            {
                var copy = m.Clone();
                copy.Id = Document.AllocateId(doc, "d", occupied);
                doc.Datums.Add(copy);
            }
        }, reason: "datum");
        SetStatus(Loc.F("Created default datums: {0} plane(s) and {1} axis/axes.", planes, axes), true);
    }

    private void ScaleByFactor(double factor, string action, string done)
    {
        if (_session.Bbox == null) return;
        if (!PartTransform.CanScale(_session.Store.Doc, factor))
        {
            SetStatus(Loc.T("The part cannot be scaled by that ratio."), true);
            return;
        }
        _session.FitPending = true;
        _session.Store.Change(Loc.T(action), doc => PartTransform.ScalePart(doc, factor));
        SetStatus(Loc.T(done), true);
    }

    /// <summary>Plane reference for the current selection (plane or planar face).</summary>
    internal PlaneRef? SelectedPlaneRef()
    {
        var it = _session.Selection.Items.FirstOrDefault();
        if (it == null) return null;
        if (it.Kind == SelKinds.Plane) return it.Ref;
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < _session.Faces.Count)
        {
            var f = _session.Faces[it.Index];
            if (f.Normal != null) return SelItem.FacePlaneRef(f);
        }
        return null;
    }

    internal Frame? FrameOfPlane(PlaneRef? r)
    {
        if (r == null) return null;
        if (r.Kind == "base") return Planes.BASE_FRAMES.TryGetValue(r.Plane, out var fr) ? fr : null;
        if (r.Kind == "face" && r.Face != null)
        {
            var face = _session.Faces.FirstOrDefault(x => x.Name == r.Face.Name);
            if (face?.Frame is not Frame f) return null;
            return r.X != null ? Planes.PlaneFrame(f.O, f.N, r.X) : f;
        }
        return null;
    }

    // ---- measurement formatting shared by the status bar and the panels ----

    /// <summary>dialog.ts formatGroup: values formatted together with the precision the smallest scale needs.</summary>
    internal static string[] FormatGroup(double[] vs, int d)
    {
        var big = 0.0;
        foreach (var v in vs) big = Math.Max(big, Math.Abs(v));
        var places = big > 0 && big < 1 ? Math.Max(d, 2 - Math.Floor(Math.Log10(big))) : d;
        return vs.Select(v =>
        {
            var clean = Math.Abs(v) < big * 1e-9 ? 0 : v;
            if (places > 8)
                return clean == 0 ? "0" : clean.ToString("0.###e+0", System.Globalization.CultureInfo.InvariantCulture);
            return Units.FormatNumber(clean, places);
        }).ToArray();
    }

    /// <summary>The one-line description of a selected item shown in the status bar (app.describe).</summary>
    private string Describe(SelItem it)
    {
        var doc = _session.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = doc.Decimals;
        string Len(double v) => FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        switch (it.Kind)
        {
            case SelKinds.Face:
            {
                if (it.Index < 0 || it.Index >= _session.Faces.Count) return Loc.T("Face");
                var f = _session.Faces[it.Index];
                var owner = _session.Store.Feature(f.Feature);
                var area = FormatGroup(new[] { f.Area / (u.Scale * u.Scale) }, dec)[0];
                return Loc.F("Face ({0}) of {1}  Area {2} {3}²", Loc.T(f.Type), Loc.T(owner?.Name ?? "the part"), area, u.Length);
            }
            case SelKinds.Edge:
            {
                if (it.Index < 0 || it.Index >= _session.Edges.Count) return Loc.T("Edge");
                var e = _session.Edges[it.Index];
                var s = Loc.F("Edge ({0})  Length {1}", Loc.T(e.Type), Len(e.Length));
                if (e.Radius is double r && r != 0) s += Loc.F("  Radius {0}", Len(r));
                return s;
            }
            case SelKinds.Vertex:
            {
                var p = it.P;
                var xyz = FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec);
                return Loc.F("Vertex  {0}", string.Join(", ", xyz));
            }
            case SelKinds.SectionFace:
            {
                if (SectionFaceOf(it) is not { } f) return Loc.T("Section geometry");
                var area = FormatGroup(new[] { f.Area / (u.Scale * u.Scale) }, dec)[0];
                return Loc.F("Section Face  Area {0} {1}²", area, u.Length);
            }
            case SelKinds.SectionEdge:
            {
                if (SectionEdgeOf(it) is not { } e) return Loc.T("Section geometry");
                var s = Loc.F("Section Edge ({0})  Length {1}", Loc.T(e.Type), Len(e.Length));
                if (e.Radius is double er && er != 0) s += Loc.F("  Radius {0}", Len(er));
                return s;
            }
            case SelKinds.SectionVertex:
            {
                if (SectionVertexOf(it) is not { } v) return Loc.T("Section geometry");
                var xyz = FormatGroup(new[] { v.P.X / u.Scale, v.P.Y / u.Scale, v.P.Z / u.Scale }, dec);
                return Loc.F("Section Vertex  {0}", string.Join(", ", xyz));
            }
            case SelKinds.Plane:
            {
                var r = it.Ref;
                if (r == null) return Loc.T("Plane");
                if (r.Kind == "base") return Planes.BASE_PLANE_NAMES.TryGetValue(r.Plane, out var n) ? Loc.T(n) : Loc.T("Plane");
                return Loc.T("Plane");
            }
            case SelKinds.Origin:
                return Loc.T("Origin");
            case SelKinds.DatumPlane:
                return DatumVisuals.LabelForId(doc, it.Name);
            case SelKinds.DatumAxis:
                return DatumVisuals.LabelForId(doc, it.Name);
            case SelKinds.DatumPoint:
            {
                if (doc.Datums is { } datums)
                {
                    var d = datums.FirstOrDefault(x => x != null && x.Id == it.Name && x.Kind == DatumKind.Point);
                    if (d != null)
                    {
                        var xyz = FormatGroup(new[] { d.Origin.X / u.Scale, d.Origin.Y / u.Scale, d.Origin.Z / u.Scale }, dec);
                        return DatumVisuals.LabelForId(doc, it.Name) + "  " + string.Join(", ", xyz);
                    }
                }
                return DatumVisuals.LabelForId(doc, it.Name);
            }
            default:
                return "";
        }
    }
}
