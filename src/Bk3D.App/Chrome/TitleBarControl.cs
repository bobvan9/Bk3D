// Title bar: the application icon and workspace name, the menubar (File, Edit,
// View, Tools, Help), quick access tools, the centered document name with its
// state, command search, theme and settings. Ported from
// reference/everything/src/cad/src/ui/shell.js and app.js (AGPL-3.0-only); the
// three-menu layout from the parametric app's shell.ts.

using Bk3D.App.ThreeD;
using Bk3D.Editor;

namespace Bk3D.App.Chrome;

internal interface ITitleHost
{
    Form HostForm { get; }
    ThemeMode ThemePreference { get; }
    void SetThemeMode(ThemeMode mode);
    void ShowOptions();
    ThreeDWorkspace ThreeD { get; }

    /// <summary>The title-bar menus of the workspace (File, Edit, View, Tools, Help).</summary>
    (string Label, Func<List<MenuItem>> Items)[] TitleMenus();

    /// <summary>The quick access buttons, left to right.</summary>
    List<TitleQuick> TitleQuick(float width);

    /// <summary>"Edited", "Saved" or empty, shown beside the document name.</summary>
    string DocState { get; }

    /// <summary>Which per-window palette colour this window uses.</summary>
    int WindowColorIndex { get; }

    /// <summary>Whether the document label is coloured (more than one main window is open).</summary>
    bool ShowWindowColor { get; }
}

/// <summary>One quick access button on the title bar; a separator when Separator is set.</summary>
internal sealed record TitleQuick(string Id, string Icon, string Label, string? Keys, bool Enabled, Action Click,
    bool Pressed = false, string? Desc = null)
{
    public bool Separator { get; init; }

    public static TitleQuick Sep(string id = "sep") => new(id, "", "", null, false, () => { }) { Separator = true };
}

internal sealed partial class TitleBarControl : Control
{
    private const float H = 40;

    private readonly ITitleHost _host;
    private string _title = "Part1";
    private bool _edited;
    private readonly List<Region> _regions = new();
    private string? _hot;

    private sealed class Region
    {
        public RectangleF Rect;
        public string Tag = "";
        public Action? Click;
        public TipSpec? Tip;
    }

    public TitleBarControl(ITitleHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
    }

    public void SetTitle(string name, bool modified)
    {
        if (_title == name && _edited == modified) return;
        _title = name;
        _edited = modified;
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = (int)Math.Ceiling(H * ChromeStyle.Scale(this));
        if (_searchBox != null) PlaceSearchBox();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        PaintBar(e.Graphics, Width / s);
    }

    private static ModuleKind ActiveModule() => ModuleKind.ThreeD;

    private void ShowThemeMenu()
    {
        Tooltips.Hide();
        var pref = _host.ThemePreference;
        var items = new List<MenuItem>
        {
            new() { Label = "System", Icon = MenuIcon.FromName("contrast"), Checked = pref == ThemeMode.System, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.System) },
            new() { Label = "Light", Icon = MenuIcon.FromName("sun"), Checked = pref == ThemeMode.Light, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.Light) },
            new() { Label = "Dark", Icon = MenuIcon.FromName("moon"), Checked = pref == ThemeMode.Dark, Radio = true, Action = () => _host.SetThemeMode(ThemeMode.Dark) },
        };
        var s = ChromeStyle.Scale(this);
        var reg = _regions.FirstOrDefault(r => r.Tag == "theme");
        var x = reg != null ? (int)(reg.Rect.Right * s) : Width - 40;
        var p = PointToScreen(new Point(x, (int)(36 * s)));
        MenuPopup.ShowMenu(_host.HostForm, items, new Rectangle(p.X, p.Y, 0, 0), alignRight: true,
            theme: ThreeDTheme.Ui());
    }

    // Input -----------------------------------------------------------------

    private string? Hit(PointF p)
    {
        for (var i = _regions.Count - 1; i >= 0; i--)
            if (_regions[i].Rect.Contains(p)) return _regions[i].Tag;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var tag = Hit(p);
        if (tag != _hot)
        {
            _hot = tag;
            Invalidate();
        }
        var region = _regions.FirstOrDefault(r => r.Tag == tag);
        if (region?.Tip != null) Tooltips.Hover(this, region.Tip, Cursor.Position);
        else Tooltips.Hide();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = null;
        Tooltips.Hide();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var region = _regions.LastOrDefault(r => r.Rect.Contains(new PointF(e.X / s, e.Y / s)));
        if (region == null) return;
        Tooltips.Hide();
        region.Click?.Invoke();
    }
}
