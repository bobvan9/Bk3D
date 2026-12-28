// Popover menus, ported from reference/everything/src/cad/src/ui/menu.js
// (AGPL-3.0-only): arrow-key navigation, letter jump, submenus, check and
// radio marks, shortcuts, and viewport-aware placement.

using System.Runtime.InteropServices;

namespace Bk3D.App.Chrome;

internal sealed class MenuIcon
{
    public string? Name { get; init; }

    public static MenuIcon FromName(string? name) => new() { Name = name };
}

internal sealed class MenuItem
{
    public string? Label;
    public MenuIcon? Icon;
    public string? Shortcut;
    public bool Checked;
    public bool Radio;
    public bool Disabled;
    public bool Separator;
    public Action? Action;
    public List<MenuItem>? Submenu;
}

internal sealed class MenuPopup : Form
{
    private static readonly List<MenuPopup> Open = new();
    private static bool _bulkClosing;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

    private readonly List<MenuItem> _items;
    private readonly UiTheme _theme;
    private readonly List<RectangleF> _rects = new();
    private int _hot = -1;
    private MenuPopup? _child;
    private bool _ignoreDeactivate;
    private readonly bool _parentMenu;
    private readonly Form? _rootOwner;
    private readonly Action<int>? _onNavigate;
    private readonly bool _focusLast;

    private MenuPopup(List<MenuItem> items, bool parentMenu, UiTheme theme, Form? rootOwner,
        Action<int>? onNavigate = null, bool focusLast = false)
    {
        _items = items;
        _parentMenu = parentMenu;
        _theme = theme;
        _rootOwner = rootOwner;
        _onNavigate = onNavigate;
        _focusLast = focusLast;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = _theme.BgElev;
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Padding = new Padding(0);
        EnableRoundedCorners(6f);
    }

    public static MenuPopup? ShowMenu(Form? owner, IEnumerable<MenuItem> items, Rectangle anchor, bool alignRight = false,
        UiTheme? theme = null, Action<int>? onNavigate = null, bool focusLast = false)
    {
        CloseAll();
        var menu = new MenuPopup(items.Where(i => i != null).ToList(), parentMenu: false, theme ?? ThemeManager.Active,
            owner, onNavigate, focusLast);
        menu.ComputeSize();
        menu.Place(anchor, alignRight);
        Open.Add(menu);
        menu.Show(owner);
        menu.Focus();
        if (focusLast) menu.PickLast();
        else menu.PickFirst();
        return menu;
    }

    /// <summary>Dismisses every open menu (Escape outside a focused menu, viewport clicks).</summary>
    public static void CloseAllMenus() => CloseAll();

    private static void CloseAll()
    {
        _bulkClosing = true;
        try
        {
            while (Open.Count > 0)
            {
                var m = Open[^1];
                Open.RemoveAt(Open.Count - 1);
                m._child = null;
                if (!m.IsDisposed) m.Close();
            }
        }
        finally
        {
            _bulkClosing = false;
        }
    }

    private void CloseFromHere()
    {
        var i = Open.IndexOf(this);
        if (i < 0)
        {
            if (!IsDisposed) Close();
            return;
        }
        _bulkClosing = true;
        try
        {
            while (Open.Count > i)
            {
                var m = Open[^1];
                Open.RemoveAt(Open.Count - 1);
                if (!ReferenceEquals(m, this) && !m.IsDisposed) m.Close();
            }
        }
        finally
        {
            _bulkClosing = false;
        }
        _child = null;
        if (!IsDisposed) Close();
    }

    private void ComputeSize()
    {
        var labelFont = ChromeStyle.Ui(12);
        var kbdFont = ChromeStyle.Ui(11, mono: true);
        var max = 0f;
        foreach (var it in _items)
        {
            if (it.Separator) continue;
            var w = 4f + 14 + 8 + 16 + 8;
            w += ChromeStyle.Measure(null, it.Label ?? "", labelFont).Width;
            if (it.Shortcut != null) w += 8 + ChromeStyle.Measure(null, it.Shortcut, kbdFont).Width;
            if (it.Submenu != null) w += 8 + 14;
            w += 8;
            max = Math.Max(max, w);
        }
        var width = Math.Clamp((int)Math.Ceiling(max) + 8, 200, 360);
        var height = BuildLayout(width);
        var s = ChromeStyle.Scale(this);
        Size = new Size((int)Math.Ceiling(width * s), (int)Math.Ceiling(height * s));
        MinimumSize = Size;
    }

    /// <summary>Fills <see cref="_rects"/>, one DIP rectangle per item, and returns the menu height.</summary>
    private float BuildLayout(float width)
    {
        _rects.Clear();
        var y = 4f;
        foreach (var it in _items)
        {
            var h = it.Separator ? 9f : 30f;
            _rects.Add(new RectangleF(4, y, width - 8, h));
            y += h;
        }
        return y + 4f;
    }

    private void Place(Rectangle anchor, bool alignRight)
    {
        var s = ChromeStyle.Scale(this);
        var w = Width;
        var h = Height;
        var x = alignRight ? anchor.Right - w : anchor.Left;
        var y = anchor.Bottom + (int)(2 * s);
        var screen = Screen.FromPoint(anchor.Location).WorkingArea;
        if (y + h > screen.Bottom - 8 && anchor.Top - h - (int)(2 * s) > screen.Top + 8)
            y = anchor.Top - h - (int)(2 * s);
        x = Math.Max(screen.Left + 8, Math.Min(x, screen.Right - w - 8));
        y = Math.Max(screen.Top + 8, Math.Min(y, screen.Bottom - h - 8));
        Location = new Point(x, y);
    }

    private void PickFirst()
    {
        _hot = -1;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Separator || _items[i].Disabled) continue;
            _hot = i;
            break;
        }
        Invalidate();
    }

    private void PickLast()
    {
        _hot = -1;
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].Separator || _items[i].Disabled) continue;
            _hot = i;
            break;
        }
        Invalidate();
    }

    private RectangleF ItemRect(int index) => _rects[index];

    private int HitTest(PointF p)
    {
        var i = HitTestAny(p);
        return i >= 0 && !_items[i].Disabled ? i : -1;
    }

    private int HitTestAny(PointF p)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Separator) continue;
            if (ItemRect(i).Contains(p)) return i;
        }
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var s = ChromeStyle.BeginScale(e.Graphics, this);
        var w = Width / s;
        var h = Height / s;
        using (var bg = new SolidBrush(_theme.BgElev)) e.Graphics.FillRectangle(bg, 0, 0, w, h);
        ChromeStyle.Stroke(e.Graphics, new RectangleF(0, 0, w, h), 6f, _theme.BorderStrong);
        var labelFont = ChromeStyle.Ui(12);
        var kbdFont = ChromeStyle.Ui(11, mono: true);
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = ItemRect(i);
            if (it.Separator)
            {
                using var pen = new Pen(_theme.Border);
                e.Graphics.DrawLine(pen, r.X + 2, r.Y + 4, r.Right - 2, r.Y + 4);
                continue;
            }
            if (i == _hot)
                ChromeStyle.Fill(e.Graphics, new RectangleF(r.X, r.Y, r.Width, 30), 4, _theme.AccentSoft);
            var x = r.X + 4;
            if (it.Checked)
                ChromeStyle.Icon(e.Graphics, "check", new RectangleF(x, r.Y + 8, 14, 14), _theme.AccentText);
            x += 14 + 8;
            if (it.Icon?.Name != null)
                ChromeStyle.Icon(e.Graphics, it.Icon.Name, new RectangleF(x, r.Y + 7, 16, 16), _theme.FgMuted);
            x += 16 + 8;
            var color = it.Disabled ? _theme.FgFaint : _theme.Fg;
            var right = r.Right - 8;
            if (it.Submenu != null)
            {
                ChromeStyle.Icon(e.Graphics, "chevron-right", new RectangleF(right - 14, r.Y + 8, 14, 14), _theme.FgMuted);
                right -= 14 + 8;
            }
            if (it.Shortcut != null)
            {
                var kw = ChromeStyle.Measure(e.Graphics, it.Shortcut, kbdFont).Width;
                ChromeStyle.Text(e.Graphics, it.Shortcut, kbdFont, _theme.FgMuted,
                    new RectangleF(right - kw, r.Y, kw + 1, 30), StringAlignment.Far);
                right -= kw + 8;
            }
            ChromeStyle.Text(e.Graphics, it.Label ?? "", labelFont, color,
                new RectangleF(x, r.Y, Math.Max(5, right - x), 30));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var hit = HitTest(p);
        if (hit != _hot)
        {
            _hot = hit;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var s = ChromeStyle.Scale(this);
        var p = new PointF(e.X / s, e.Y / s);
        var hit = HitTest(p);
        if (hit >= 0) Activate(hit);
    }

    private void Activate(int index)
    {
        var it = _items[index];
        if (it.Disabled) return;
        if (it.Submenu != null)
        {
            var r = ItemRect(index);
            var s = ChromeStyle.Scale(this);
            var pt = PointToScreen(new Point((int)((r.Right - 2) * s), (int)((r.Y - 4) * s)));
            var screen = Screen.FromPoint(pt).WorkingArea;
            var child = new MenuPopup(it.Submenu, parentMenu: true, _theme, _rootOwner);
            child.ComputeSize();
            _ignoreDeactivate = true;
            child.Place(new Rectangle(pt.X, pt.Y, 0, 0), alignRight: false);
            _child = child;
            Open.Add(child);
            child.Show(this);
            child.Focus();
            child.PickFirst();
            _ignoreDeactivate = false;
            return;
        }
        var action = it.Action;
        var owner = _rootOwner;
        CloseAll();
        // Destroying the active child popup and its owner popup in one pass leaves Windows no
        // active window to fall back to, so the foreground lands on another application. Hand
        // it back to the window the menu belongs to before the command runs.
        RestoreOwner(owner);
        action?.Invoke();
    }

    private static void RestoreOwner(Form? owner)
    {
        if (owner == null || owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) return;
        owner.Activate();
        var hwnd = owner.Handle;
        if (hwnd != IntPtr.Zero && GetForegroundWindow() != hwnd) SwitchToThisWindow(hwnd, false);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_bulkClosing || _ignoreDeactivate) return;
        if (_child is { IsDisposed: false, Visible: true }) return;
        CloseAll();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var list = _items;
        switch (keyData)
        {
            case Keys.Down:
                Move(1);
                return true;
            case Keys.Up:
                Move(-1);
                return true;
            case Keys.Home:
                PickFirst();
                return true;
            case Keys.End:
                for (var i = list.Count - 1; i >= 0; i--)
                    if (!list[i].Separator && !list[i].Disabled)
                    {
                        _hot = i;
                        Invalidate();
                        break;
                    }
                return true;
            case Keys.Escape:
                CloseFromHere();
                return true;
            case Keys.Left:
                if (_parentMenu)
                {
                    CloseFromHere();
                    return true;
                }
                if (_onNavigate != null)
                {
                    CloseAll();
                    _onNavigate(-1);
                }
                return true;
            case Keys.Right:
                if (_hot >= 0 && list[_hot].Submenu != null) Activate(_hot);
                else if (!_parentMenu && _onNavigate != null)
                {
                    CloseAll();
                    _onNavigate(1);
                }
                return true;
            case Keys.Enter:
            case Keys.Space:
                if (_hot >= 0) Activate(_hot);
                return true;
            case Keys.Tab:
                CloseAll();
                RestoreOwner(_rootOwner);
                return true;
        }
        if (keyData >= Keys.A && keyData <= Keys.Z)
        {
            var ch = (char)('A' + (keyData - Keys.A));
            Jump(ch);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Move(int dir)
    {
        var count = _items.Count;
        if (count == 0) return;
        var i = _hot;
        for (var k = 0; k < count; k++)
        {
            i = (i + dir + count) % count;
            var it = _items[i];
            if (it.Separator || it.Disabled) continue;
            _hot = i;
            Invalidate();
            return;
        }
    }

    private void Jump(char ch)
    {
        var list = _items;
        var start = _hot;
        for (var k = 1; k <= list.Count; k++)
        {
            var i = (start + k + list.Count) % list.Count;
            var it = list[i];
            if (it.Separator || it.Disabled) continue;
            if ((it.Label ?? "").StartsWith(ch.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                _hot = i;
                Invalidate();
                return;
            }
        }
    }
}
