// The PropertyManager side of the parametric workspace: the panel host in the
// left pane, the OK/Cancel corner over the viewport and the panel lifecycle
// (app.ts openPanel / closePanel / exitModes / preview rebuild).

using Bk3D.App.Chrome;
using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;

namespace Bk3D.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private ThreeDPmControl _pm = null!;
    /// <summary>The pane's lower slot. A tool that pins the pane (the section view) stays in the
    /// upper slot while another tool is docked underneath, so both windows are on screen at once.</summary>
    private ThreeDPmControl _pm2 = null!;
    private int _confirmHot;
    private int _confirmDown;
    private bool _closingPanel;

    internal DocStore Store => _session.Store;
    internal List<FaceInfo> Faces => _session.Faces;
    internal List<EdgeInfo> Edges => _session.Edges;
    internal BBox? BBox => _session.Bbox;
    internal MeshData? Mesh => _session.Mesh;
    internal bool MeshOnly => _session.MeshOnly;
    internal Selection Sel => _session.Selection;
    internal Vec3? LastPickPoint => _viewport.LastPoint;

    internal string CameraViewName() => _viewport.Camera.ViewName() ?? "";

    internal Renderer Renderer => _viewport.Renderer;

    internal void PreviewSection(SectionPlane plane) => _viewport.PreviewSection(plane);

    internal void PreviewSections(IReadOnlyList<SectionPlane> planes) => _viewport.PreviewSections(planes);

    internal MeasureResult Measure(MeasureTarget a, MeasureTarget b) => _session.Measure(a, b);

    private HashSet<string> ActiveSectionTokens()
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plane in Renderer.Sections)
        {
            var token = _session.SectionTokenNow(plane);
            if (token.Length > 0) tokens.Add(token);
        }
        return tokens;
    }

    internal bool SectionItemCurrent(SelItem it)
    {
        if (!SelItem.IsSectionKind(it.Kind) || it.SectionKey.Length == 0) return false;
        foreach (var plane in Renderer.Sections)
            if (_session.SectionTokenNow(plane) == it.SectionKey) return true;
        return false;
    }

    internal SectionFaceInfo? SectionFaceOf(SelItem it)
    {
        if (it.Kind != SelKinds.SectionFace || !SectionItemCurrent(it)) return null;
        var sm = _session.SectionByToken(it.SectionKey);
        return sm != null && it.Index >= 0 && it.Index < sm.Faces.Count ? sm.Faces[it.Index] : null;
    }

    internal SectionEdgeInfo? SectionEdgeOf(SelItem it)
    {
        if (it.Kind != SelKinds.SectionEdge || !SectionItemCurrent(it)) return null;
        var sm = _session.SectionByToken(it.SectionKey);
        return sm != null && it.Index >= 0 && it.Index < sm.Edges.Count ? sm.Edges[it.Index] : null;
    }

    internal SectionVertexInfo? SectionVertexOf(SelItem it)
    {
        if (it.Kind != SelKinds.SectionVertex || !SectionItemCurrent(it)) return null;
        var sm = _session.SectionByToken(it.SectionKey);
        return sm != null && it.Index >= 0 && it.Index < sm.Vertices.Count ? sm.Vertices[it.Index] : null;
    }

    internal bool SectionItemValid(SelItem it) => it.Kind switch
    {
        SelKinds.SectionFace => SectionFaceOf(it) != null,
        SelKinds.SectionEdge => SectionEdgeOf(it) != null,
        SelKinds.SectionVertex => SectionVertexOf(it) != null,
        _ => false,
    };

    internal void PruneSectionSelection()
    {
        var tokens = ActiveSectionTokens();
        _session.Selection.RemoveWhere(it => SelItem.IsSectionKind(it.Kind) && !tokens.Contains(it.SectionKey));
        if (_session.Selection.Hover is { } h && SelItem.IsSectionKind(h.Kind) && !tokens.Contains(h.SectionKey))
            _session.Selection.SetHover(null);
    }

    internal void SyncSectionState(bool refresh = true)
    {
        PruneSectionSelection();
        _panel?.OnSectionChanged();
        _panel2?.OnSectionChanged();
        if (refresh) _viewport.RefreshStates();
        _commands.NotifyChanged();
    }

    internal MassProperties? GetMassProperties() => _session.MassProperties();

    internal void RefreshPanel()
    {
        if (_panel != null || _panel2 != null) ShowPmHost();
    }

    internal UnitContext UnitCtx() => new()
    {
        Units = _session.Store.Doc.Units,
        Decimals = _session.Store.Doc.Decimals,
    };

    private void WirePanelHooks()
    {
        _pm = new ThreeDPmControl { Visible = false, OnOkCancel = ok => ClosePanel(ok) };
        _pm2 = new ThreeDPmControl { Visible = false, OnOkCancel = ok => ClosePanel(ok, second: true) };
        Controls.Add(_pm);
        Controls.Add(_pm2);
        _pm.BringToFront();
        _pm2.BringToFront();
        _viewport.FilterOf = PickFilterNow;
        _viewport.ExtraHighlightsOf = ViewportExtraHighlights;
    }

    /// <summary>Hands a pick in the graphics area to a panel: the tool opened last (the one docked
    /// under the section view) first, then the other one if it has nothing that fits.</summary>
    private bool RoutePick(SelItem item, bool additive)
    {
        var first = _panel2 ?? _panel;
        var second = ReferenceEquals(first, _panel2) ? _panel : _panel2;
        if (first != null && first.OnPick(item, additive)) return true;
        return second != null && second.OnPick(item, additive);
    }

    private PickFilter PickFilterNow()
    {
        var panels = new[] { _panel, _panel2 };
        if (_panel == null && _panel2 == null) return new PickFilter
        {
            Face = true, Edge = true, Vertex = true, Plane = true,
            DatumPlane = true, DatumAxis = true, DatumPoint = true,
        };
        var f = panels[0]?.Filter() ?? new PickFilter();
        var g = panels[1]?.Filter() ?? new PickFilter();
        return new PickFilter
        {
            Face = f.Face || g.Face || f.PlanarOnly || g.PlanarOnly,
            Edge = f.Edge || g.Edge,
            Vertex = f.Vertex || g.Vertex,
            Plane = f.Plane || g.Plane,
            PlanarOnly = f.PlanarOnly || g.PlanarOnly,
            RadiusOnly = f.RadiusOnly || g.RadiusOnly,
            LinearOnly = f.LinearOnly || g.LinearOnly,
            DatumPlane = f.DatumPlane || g.DatumPlane,
            DatumAxis = f.DatumAxis || g.DatumAxis,
            DatumPoint = f.DatumPoint || g.DatumPoint,
        };
    }

    private List<SelItem>? PanelExtraHighlights()
    {
        if (_panel == null && _panel2 == null) return null;
        var output = new List<SelItem>();
        CollectHighlights(_panel, output);
        CollectHighlights(_panel2, output);
        return output;
    }

    private void CollectHighlights(PropertyPanel? panel, List<SelItem> output)
    {
        if (panel == null) return;
        foreach (var b in panel.Boxes)
        {
            foreach (var it in b.Items)
            {
                var r = it.Item == null ? null
                    : SelItem.IsSectionKind(it.Item.Kind)
                        ? (SectionItemCurrent(it.Item) ? it.Item : null)
                        : (it.Item.Kind == SelKinds.Face || it.Item.Kind == SelKinds.Edge)
                            ? SelItem.RemapItem(it.Item, _session.Faces, _session.Edges)
                            : it.Item;
                if (r != null) output.Add(r);
                if (it.Highlights != null)
                    foreach (var h in it.Highlights())
                        if (!SelItem.IsSectionKind(h.Kind) || SectionItemCurrent(h)) output.Add(h);
            }
        }
    }

    /// <summary>What the view highlights besides its own selection: the panel's referenced entities
    /// and the component picked in the assembly tree.</summary>
    private List<SelItem>? ViewportExtraHighlights()
    {
        var panel = PanelExtraHighlights();
        var tree = AssemblyHighlightItems();
        if (tree == null || tree.Count == 0) return panel;
        if (panel == null) return tree;
        panel.AddRange(tree);
        return panel;
    }

    // ---- panel lifecycle (app.ts openPanel / closePanel / exitModes) ----

    internal void RequestRebuild()
    {
        if (_closingPanel || _loading) return;
        RebuildNow();
    }

    internal void FitOnNextBuild() => _session.FitPending = true;

    internal void OpenPanel(PropertyPanel p)
    {
        // The pane holds two tools at most. A panel that pins the pane (the section view) keeps the
        // upper slot while the tool opened afterwards docks below it, so a measurement can be taken
        // on the cut and the section window stays open next to it.
        if (_panel == null)
        {
            _panel = p;
        }
        else if (ReferenceEquals(_panel, p))
        {
        }
        else if (p.Sticky)
        {
            if (_panel.Sticky)
            {
                // The section view is already open in the upper slot: keep it, drop the new instance.
                p.Dispose();
            }
            else
            {
                if (_panel2 != null) DropPanel(_panel2, second: true);
                var other = _panel;
                _panel = p;
                _panel2 = other;
            }
        }
        else if (_panel.Sticky)
        {
            if (_panel2 != null) DropPanel(_panel2, second: true);
            _panel2 = p;
        }
        else
        {
            if (_panel2 != null) DropPanel(_panel2, second: true);
            DropPanel(_panel, second: false);
            _panel = p;
        }
        p.OnFilterChange = () => _viewport.RehoverSoon();
        _viewport.RehoverSoon();
        ShowPmHost();
        if (!_viewport.Focused && !_start.Focused) HostOf(p)?.Focus();
        SetStatus(p.Title);
        _viewport.RefreshStates();
        RequestRebuild();
        _commands.NotifyChanged();
        Invalidate();
    }

    /// <summary>Closing the section window takes the cut with it: the view never keeps a section
    /// that no window can switch off again.</summary>
    private void DropSectionOf(PropertyPanel p)
    {
        if (p is not SectionPanel) return;
        var r = _viewport.Renderer;
        if (!r.HasSection) return;
        r.ClearSections();
        ForgetSectionDimensions();
        SyncSectionState();
        r.RequestRender();
    }

    private ThreeDPmControl? HostOf(PropertyPanel p) =>
        ReferenceEquals(p, _panel2) ? _pm2 : ReferenceEquals(p, _panel) ? _pm : null;

    /// <summary>Drops a panel without the OK/Cancel bookkeeping: used when a tool replaces another
    /// inside the same pane.</summary>
    private void DropPanel(PropertyPanel p, bool second)
    {
        _closingPanel = true;
        try { p.Cancel(); }
        finally { _closingPanel = false; }
        p.Dispose();
        (second ? _pm2 : _pm).Unmount();
        DropSectionOf(p);
        if (second) _panel2 = null;
        else _panel = null;
    }

    internal void ClosePanel(bool ok) => ClosePanel(ok, second: false);

    internal void ClosePanel(bool ok, bool second)
    {
        var p = second ? _panel2 : _panel;
        if (p == null) return;
        var host = second ? _pm2 : _pm;
        var fromPane = host.ContainsFocus;
        var fromBody = !fromPane && !_viewport.Focused && !_start.Focused;
        if (ok)
        {
            if (!p.CheckFields()) return;
            bool done;
            _closingPanel = true;
            try
            {
                try { done = p.Ok(); }
                catch (Exception e) { p.SetMessage("error", ThreeDText.Error(e.Message)); return; }
            }
            finally { _closingPanel = false; }
            if (!done) return;
        }
        else
        {
            _closingPanel = true;
            try { p.Cancel(); }
            finally { _closingPanel = false; }
        }
        p.Dispose();
        host.Unmount();
        DropSectionOf(p);
        if (second)
        {
            _panel2 = null;
        }
        else
        {
            _panel = null;
            // A tool docked under the section view keeps the pane once that one closes.
            if (_panel2 != null)
            {
                _panel = _panel2;
                _panel2 = null;
                _pm2.Unmount();
            }
        }
        _confirmHot = 0;
        _confirmDown = 0;
        _viewport.RehoverSoon();
        if (ok) _session.Selection.Clear();
        ShowPmHost();
        if (fromPane || fromBody) FocusViewport();
        SetStatus(DefaultStatus());
        RequestRebuild();
        _viewport.RefreshStates();
        _commands.NotifyChanged();
        Invalidate();
    }

    internal void CloseAllPanels()
    {
        if (_panel2 != null) ClosePanel(false, second: true);
        if (_panel != null) ClosePanel(false);
    }

    private void ExitModes()
    {
        DisposePanel(_active);
        if (_viewport.Renderer.HasSection)
        {
            _viewport.Renderer.ClearSections();
            ForgetSectionDimensions();
            SyncSectionState();
        }
    }

    internal void InsertFeature(Feature f) => InsertFeature(_active, f);

    private void InsertFeature(PartWindow win, Feature f)
    {
        win.Session.Store.Change(Loc.F("Add {0}", f.Name), doc =>
        {
            doc.Features.Add(f);
            if (doc.Material == null) doc.Material = Materials.DefaultImportMaterial();
        });
    }

    internal void RefreshViewOverlays() => _viewport.RefreshOverlays();

    internal void SetView(string name) => _viewport.SetView(name);

    // ---- the panel host in the left pane ----

    private void LayoutPm()
    {
        if (_pm == null) return;
        var topOn = _activated && _panel != null;
        var bottomOn = _activated && _panel2 != null;
        _pm.Visible = topOn;
        _pm2.Visible = bottomOn;
        if (!topOn && !bottomOn) return;
        var s = ChromeStyle.Scale(this);
        var statusPx = (int)Math.Ceiling(StatusH * s);
        var y = (int)Math.Ceiling((RibbonHeightCss + WindowBarHeightCss) * s);
        var w = Math.Max(1, (int)Math.Round((_leftW - 1) * s));
        var h = Math.Max(1, ClientSize.Height - y - statusPx);
        if (topOn && bottomOn)
        {
            // Two windows share the pane: the pinned section view keeps the larger upper half,
            // the tool opened on the cut scrolls in its own half underneath.
            var topH = Math.Max(1, (int)Math.Round(h * 0.58));
            _pm.SetBounds(0, y, w, topH);
            _pm2.SetBounds(0, y + topH, w, Math.Max(1, h - topH));
            _pm.Relayout();
            _pm2.Relayout();
            return;
        }
        var host = topOn ? _pm : _pm2;
        host.SetBounds(0, y, w, h);
        host.Relayout();
    }

    // ---- the OK / Cancel corner over the viewport ----

    private static RectangleF ConfirmOkRect(float w) => new(w - 10 - 40, 8, 40, 40);

    private static RectangleF ConfirmCancelRect(float w) => new(w - 10 - 40, 52, 40, 40);

    /// <summary>The open panel that shows the OK/Cancel corner over the viewport, if any. The
    /// section view and the measure tool close from their own header instead.</summary>
    private PropertyPanel? ConfirmPanel()
    {
        if (_panel2?.Confirm == true && _pm2.ContainsFocus) return _panel2;
        if (_panel?.Confirm == true && _pm.ContainsFocus) return _panel;
        if (_panel2?.Confirm == true) return _panel2;
        return _panel?.Confirm == true ? _panel : null;
    }

    internal int HitConfirm(float x, float y)
    {
        if (ConfirmPanel() == null) return 0;
        var w = _viewport.ClientSize.Width / ChromeStyle.Scale(_viewport);
        if (ConfirmOkRect(w).Contains(x, y)) return 1;
        if (ConfirmCancelRect(w).Contains(x, y)) return 2;
        return 0;
    }

    /// <summary>Confirms or cancels through the corner, on whichever panel owns it.</summary>
    internal void CloseConfirmPanel(bool ok)
    {
        var p = ConfirmPanel();
        if (p == null) return;
        ClosePanel(ok, ReferenceEquals(p, _panel2));
    }

    private void PaintConfirmCorner(UiGraphics g, float w)
    {
        if (ConfirmPanel() == null) return;
        for (var slot = 1; slot <= 2; slot++)
        {
            var r = slot == 1 ? ConfirmOkRect(w) : ConfirmCancelRect(w);
            var bg = _confirmDown == slot ? ThreeDTheme.Color("--active")
                : _confirmHot == slot ? ThreeDTheme.Color("--hover")
                : ThreeDTheme.Color("--panel", 230);
            ChromeStyle.Fill(g, r, 5, bg);
            ChromeStyle.Stroke(g, r, 5, ThreeDTheme.Color("--border"));
            ChromeStyle.Icon(g, ThreeDIcon(slot == 1 ? "check" : "close"),
                new RectangleF(r.X + 9, r.Y + 9, 22, 22),
                ThreeDTheme.Color(slot == 1 ? "--success" : "--danger"));
        }
    }
}
