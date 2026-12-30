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
    private readonly TrayIcon? _tray;
    private MainWindow? _lastActive;
    private UpdateDownloadNoticeDialog? _updateDownloadNotice;
    private bool _hintShown;
    private bool _exiting;
    private bool _updateExit;
    private bool _trayOnly;
    private bool _disposed;

    public AppWindows(System.Windows.Application app)
    {
        _app = app;
        Loc.Set(AppStore.LoadLanguage());
        Current = this;
        _marshal = new Control();
        _ = _marshal.Handle;
        try
        {
            _tray = new TrayIcon(ShowLast, CheckUpdatesFromTray, ShowSettingsFromTray, ExitAll);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Tray icon could not be created.", ex);
        }
        UpdateService.AutoStatusChanged += OnAutoUpdateStatusChanged;
        UpdateService.StartAutoUpdater(HasUnsavedWork, ShowUpdateNotice, RequestExitForUpdate);
    }

    /// <summary>The running app's window manager; null in tests that host a window on their own.</summary>
    public static AppWindows? Current { get; private set; }

    public int WindowCount => _forms.Count;

    /// <summary>The app stays alive with no windows when startup is minimized to the tray.</summary>
    public bool KeepRunning => !_updateExit && (_forms.Count > 0 || _trayOnly);

    public void Start(string[] args)
    {
        var startup = Program.ResolveStartup(args);
        if (startup != null)
        {
            OpenWindow(startup);
            return;
        }
        if (StartsInTray(AppStore.LoadStartupWindow()))
        {
            _trayOnly = true;
            AppLog.Info("Started minimized to the tray.");
            ShowTrayHintOnce();
            return;
        }
        OpenWindow();
    }

    internal static bool StartsInTray(StartupWindowSettings settings) =>
        settings.Normalized().Mode == StartupWindowMode.MinimizedToTray;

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
            form.RestoreWindow();
            return;
        }
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreWindow();
            if (target.OpenFromShell(path)) return;
        }
        OpenWindow(path);
    }

    private MainWindow OpenWindow(string? path = null)
    {
        _trayOnly = false;
        AppLog.Info(path is { Length: > 0 } p ? $"Open window: {p}" : "Open window");
        var form = new MainWindow(path) { WindowColorIndex = NextWindowColorIndex() };
        var createdMs = Program.StartupMs;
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
        AppLog.Info($"startup: create={createdMs} ms, show={Program.StartupMs - createdMs} ms, " +
            $"window_ready={Program.StartupMs} ms");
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
        _trayOnly = false;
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
        if (_forms.Count == 0) ExitThread();
    }

    private void ShowLast()
    {
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target != null)
        {
            target.RestoreWindow();
            return;
        }
        OpenWindow();
    }

    private void CheckUpdatesFromTray()
    {
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target == null) target = OpenWindow();
        else target.RestoreWindow();
        _ = UpdateService.CheckNowAsync(target);
    }

    private void ShowSettingsFromTray()
    {
        var target = _lastActive is { IsDisposed: false } active
            ? active
            : _forms.LastOrDefault(f => !f.IsDisposed);
        if (target == null) target = OpenWindow();
        else target.RestoreWindow();
        target.ShowSettingsDialog();
    }

    /// <summary>Switches the UI language for every window and the tray menu.</summary>
    public void SetLanguage(Lang lang)
    {
        AppStore.SaveLanguage(lang);
        if (lang == Loc.Current)
        {
            _tray?.ApplyLanguage();
            return;
        }
        Loc.Set(lang);
        _tray?.ApplyLanguage();
        foreach (var form in _forms.ToArray())
            if (!form.IsDisposed) form.RefreshLanguage();
    }

    /// <summary>The balloon note shown once per run when the first window hides.</summary>
    public void ShowTrayHintOnce()
    {
        if (_hintShown) return;
        _hintShown = true;
        _tray?.ShowHint();
    }

    /// <summary>Closes every window and ends the app from the tray's Exit action.</summary>
    public void ExitAll()
    {
        if (_exiting) return;
        _exiting = true;
        CloseUpdateDownloadNotice();
        AppLog.Info("Exit requested.");
        var forms = _forms.ToArray();
        foreach (var form in forms)
            if (!form.IsDisposed) form.CloseForExit();
        if (forms.Length == 0) ExitThread();
    }

    private bool HasUnsavedWork()
    {
        var unsaved = false;
        RunOnUi(() => unsaved = _forms.Any(f => !f.IsDisposed && f.HasUnsavedWork));
        return unsaved;
    }

    /// <summary>Shows the download progress notice as soon as a newer release is detected.</summary>
    private void OnAutoUpdateStatusChanged()
    {
        if (_disposed) return;
        try
        {
            _marshal.BeginInvoke((Action)SyncUpdateDownloadNotice);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The window manager is shutting down.
        }
    }

    private void SyncUpdateDownloadNotice()
    {
        var status = UpdateService.AutoStatus;
        if (!_disposed && !_updateExit && status.Phase == AutoUpdatePhase.Downloading && status.Release != null)
        {
            if (_updateDownloadNotice is { IsDisposed: false }) return;
            var owner = _lastActive is { IsDisposed: false, Visible: true } active
                ? active
                : _forms.LastOrDefault(f => !f.IsDisposed && f.Visible);
            var dialog = UpdateDownloadNoticeDialog.For(status.Release);
            _updateDownloadNotice = dialog;
            AppLog.Info($"Showing update download notice for Bk3D {status.Release.Version}.");
            try
            {
                if (owner != null) dialog.Show(owner);
                else dialog.Show();
            }
            catch (Exception ex)
            {
                AppLog.Warn("The update download notice could not be shown.", ex);
                _updateDownloadNotice = null;
                try { dialog.CloseNotice(); }
                catch (Exception closeEx) { AppLog.Warn("The update download notice could not be closed.", closeEx); }
            }
            return;
        }
        CloseUpdateDownloadNotice();
    }

    private void CloseUpdateDownloadNotice()
    {
        var dialog = _updateDownloadNotice;
        _updateDownloadNotice = null;
        if (dialog == null) return;
        try
        {
            dialog.CloseNotice();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The update download notice could not be closed.", ex);
        }
    }

    /// <summary>Shows the countdown notice before an automatic update installs; blocks until it finishes.</summary>
    private bool ShowUpdateNotice(string version)
    {
        var shown = false;
        RunOnUi(() =>
        {
            CloseUpdateDownloadNotice();
            if (_disposed || _updateExit) return;
            var owner = _lastActive is { IsDisposed: false, Visible: true } active
                ? active
                : _forms.LastOrDefault(f => !f.IsDisposed && f.Visible);
            AppLog.Info($"Showing update notice for Bk3D {version}.");
            using var dialog = UpdateNoticeDialog.For(version);
            if (owner != null) dialog.ShowDialog(owner);
            else dialog.ShowDialog();
            shown = dialog.ResultValue == "ok";
        });
        return shown;
    }

    /// <summary>Closes the app cleanly after the update notice and installer launch.</summary>
    private void RequestExitForUpdate()
    {
        try
        {
            if (_marshal.InvokeRequired) _marshal.BeginInvoke((Action)ExitForUpdateOnUi);
            else ExitForUpdateOnUi();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn("Could not close Bk3D for the update.", ex);
        }
    }

    private void ExitForUpdateOnUi()
    {
        if (_disposed || _updateExit) return;
        CloseUpdateDownloadNotice();
        _exiting = true;
        _updateExit = true;
        AppLog.Info("Exiting for the installer; Bk3D will start again after installation.");
        var forms = _forms.ToArray();
        foreach (var form in forms)
            if (!form.IsDisposed) form.CloseForExit();
        if (forms.Length == 0)
        {
            try { _app.Dispatcher.BeginInvoke(new Action(ExitThread)); }
            catch (InvalidOperationException) { }
        }
    }

    private void RunOnUi(Action action)
    {
        try
        {
            if (_marshal.InvokeRequired) _marshal.Invoke(action);
            else action();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The window manager is shutting down.
        }
    }

    private void ExitThread()
    {
        CloseUpdateDownloadNotice();
        try { _app.Shutdown(); }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UpdateService.AutoStatusChanged -= OnAutoUpdateStatusChanged;
        UpdateService.StopAutoUpdater();
        try { RunOnUi(CloseUpdateDownloadNotice); }
        catch (Exception ex) { AppLog.Warn("The update download notice could not be closed during shutdown.", ex); }
        _tray?.Dispose();
        if (ReferenceEquals(Current, this)) Current = null;
        _marshal.Dispose();
    }
}
