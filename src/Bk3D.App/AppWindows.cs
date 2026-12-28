// Process-wide window manager: Bk3D owns one or more main windows. Files
// handed in from outside (command line, file association, second launch,
// drag and drop) open as tabs in an existing window, or bring forward the
// window already showing the file.

using Bk3D.App.Chrome;
using Bk3D.Editor;

namespace Bk3D.App;

internal sealed class AppWindows : IDisposable
{
    private readonly System.Windows.Application _app;
    private readonly Control _marshal;
    private readonly List<MainWindow> _forms = new();
    private MainWindow? _lastActive;
    private bool _disposed;

    public AppWindows(System.Windows.Application app)
    {
        _app = app;
        Loc.Set(AppStore.LoadLanguage());
        Current = this;
        _marshal = new Control();
        _ = _marshal.Handle;
    }

    /// <summary>The running app's window manager; null in tests that host a window on their own.</summary>
    public static AppWindows? Current { get; private set; }

    public int WindowCount => _forms.Count;

    public bool KeepRunning => _forms.Count > 0;

    public void Start(string[] args) => OpenWindow(Program.ResolveStartup(args));

    /// <summary>Called on the pipe listener thread when a later launch handed its command line over.</summary>
    public void OnSecondLaunch(string[] args)
    {
        AppLog.Info($"Second launch: {AppLog.FormatArgs(args)}");
        try
        {
            _marshal.BeginInvoke((Action)(() => Dispatch(args)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The window manager is shutting down: drop the launch.
        }
    }

    private void Dispatch(string[] args)
    {
        var path = Program.ResolveStartup(args);
        if (path != null) OpenFromShell(path);
        else ShowLast();
    }

    /// <summary>Opens a file handed in from outside a window; false when its type is not supported.</summary>
    public bool OpenFileFromShell(string path)
    {
        if (!Program.IsSupportedPath(path)) return false;
        OpenFromShell(path);
        return true;
    }

    private void OpenFromShell(string path)
    {
        foreach (var form in _forms.ToArray())
        {
            if (form.IsDisposed || !form.ActivateIfOpen(path)) continue;
            form.RestoreFromTray();
            return;
        }
        var target = _forms.LastOrDefault(f => !f.IsDisposed && f.ThreeDMode)
                     ?? (_lastActive is { IsDisposed: false } active ? active : null)
                     ?? _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreFromTray();
            if (target.OpenFromShell(path)) return;
        }
        OpenWindow(path);
    }

    private MainWindow OpenWindow(string? path = null)
    {
        AppLog.Info(path is { Length: > 0 } p ? $"Open window: {p}" : "Open window");
        var form = new MainWindow(path) { WindowColorIndex = NextWindowColorIndex() };
        if (_lastActive is { Visible: true } anchor)
        {
            var step = anchor.LogicalToDeviceUnits(30);
            var wa = Screen.FromControl(anchor).WorkingArea;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(anchor.Left + step, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(anchor.Top + step, wa.Bottom - form.Height)));
        }
        form.FormClosed += (_, _) => Forget(form);
        form.Activated += (_, _) => _lastActive = form;
        _forms.Add(form);
        _lastActive = form;
        form.Show();
        RefreshWindowColors();
        return form;
    }

    /// <summary>
    /// Creates a new window as the destination for a tab dragged out of another
    /// window. It starts at <paramref name="screenPoint"/> (screen DIPs) when the
    /// tab was dropped somewhere, or cascades from <paramref name="relativeTo"/>.
    /// </summary>
    internal MainWindow OpenDetachedWindow(Point? screenPoint = null, Form? relativeTo = null)
    {
        AppLog.Info("Open window: detached tab");
        var form = new MainWindow { WindowColorIndex = NextWindowColorIndex() };
        form.StartPosition = FormStartPosition.Manual;
        if (screenPoint is { } drop)
        {
            var wa = Screen.FromPoint(drop).WorkingArea;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(drop.X - 100, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(drop.Y - 20, wa.Bottom - form.Height)));
        }
        else if ((relativeTo ?? _lastActive) is { Visible: true } anchor)
        {
            var step = anchor.LogicalToDeviceUnits(30);
            var wa = Screen.FromControl(anchor).WorkingArea;
            form.Location = new Point(
                (int)Math.Max(wa.Left, Math.Min(anchor.Left + step, wa.Right - form.Width)),
                (int)Math.Max(wa.Top, Math.Min(anchor.Top + step, wa.Bottom - form.Height)));
        }
        form.FormClosed += (_, _) => Forget(form);
        form.Activated += (_, _) => _lastActive = form;
        _forms.Add(form);
        _lastActive = form;
        form.Show();
        RefreshWindowColors();
        return form;
    }

    private int NextWindowColorIndex()
    {
        var used = _forms.Where(f => !f.IsDisposed).Select(f => f.WindowColorIndex).ToHashSet();
        for (var i = 0; i < WindowColors.Count; i++)
            if (!used.Contains(i)) return i;
        return _forms.Count % WindowColors.Count;
    }

    private void RefreshWindowColors()
    {
        foreach (var form in _forms.ToArray())
            if (!form.IsDisposed) form.RefreshTitleChrome();
    }

    private void Forget(MainWindow form)
    {
        _forms.Remove(form);
        AppLog.Info($"Window closed ({_forms.Count} left).");
        if (ReferenceEquals(_lastActive, form)) _lastActive = _forms.LastOrDefault();
        RefreshWindowColors();
        if (_forms.Count == 0) _app.Shutdown();
    }

    private void ShowLast()
    {
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreFromTray();
            return;
        }
        OpenWindow();
    }

    /// <summary>Switches the UI language for every window.</summary>
    public void SetLanguage(Lang lang)
    {
        AppStore.SaveLanguage(lang);
        if (lang == Loc.Current) return;
        Loc.Set(lang);
        foreach (var form in _forms.ToArray())
            if (!form.IsDisposed) form.RefreshLanguage();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(Current, this)) Current = null;
        _marshal.Dispose();
    }
}
