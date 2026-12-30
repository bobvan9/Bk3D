// A Bk3D main window: the shared title bar over the 3D workspace. A process
// can own several main windows; files from outside open as tabs in an existing
// window, and a part tab dragged out becomes a window of its own.

using System.Runtime.InteropServices;
using Bk3D.App.Chrome;
using Bk3D.App.ThreeD;
using Bk3D.Editor;
using ThreeDSettings = Bk3D.ThreeD.App.Settings;
using MenuItem = Bk3D.App.Chrome.MenuItem;

namespace Bk3D.App;

internal interface IThreeDHost
{
    Form HostForm { get; }
    ThemeMode ThemePreference { get; }
    void SetThemeMode(ThemeMode mode);
    void SetThreeDTitle(string name, bool modified);
    void FocusThreeDSearch();
    void Toast(string text);
    void ShowSettingsDialog();
    void ActivateWorkspace();
    ThreeDWorkspace ThreeDWorkspace { get; }
    bool IsDisposed { get; }
    void CloseDetachedSilently();
}

internal sealed class MainWindow : Form, IThreeDHost, ITitleHost
{
    private readonly TitleBarControl _title;
    private readonly ThreeDWorkspace _threeD;
    private ThemeMode _themePref;
    private string? _startupPath;
    private bool _closeConfirmed;
    // Fires once, after the bare window has been composed: a posted callback runs before the pending
    // paint, and the point of this one is that the window is visible before the expensive work starts.
    private readonly System.Windows.Forms.Timer _bootTimer = new() { Interval = 60 };
    private bool _startupFinished;

    internal int WindowColorIndex { get; set; }

    internal MainWindow(string? startupPath = null)
    {
        _startupPath = startupPath;
        Loc.Set(AppStore.LoadLanguage());
        _themePref = AppStore.LoadTheme();
        ThemeManager.Set(_themePref);
        ThreeDTheme.SyncChoice(_themePref);

        Text = "Bk3D";
        Icon = AppIcon.Small;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        ApplyInitialWindowSize();
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.Dpi;

        _threeD = new ThreeDWorkspace(this) { Visible = false };
        var workspaceMs = Program.StartupMs;
        _title = new TitleBarControl(this);
        var titleMs = Program.StartupMs;
        Controls.Add(_threeD);
        Controls.Add(_title);

        // The chrome's layout and the workspace's activation cost about a second together. The window
        // can be on screen before either of them runs, so the user sees Bk3D starting rather than
        // nothing at all: Load paints the bare window, and this timer (which fires after that paint,
        // unlike a posted callback) does the rest and then opens the file it was asked to open.
        _bootTimer.Tick += (_, _) =>
        {
            _bootTimer.Stop();
            FinishStartup();
        };

        ThemeManager.Changed += ApplyTheme;
        Resize += (_, _) => ArrangeChrome();
        DpiChanged += (_, _) => ArrangeChrome();
        Load += (_, _) =>
        {
            ArrangeShell();
            ApplyTheme();
            // Ask for the bare window now; the boot timer waits out the composition that follows, so
            // this frame is on screen before the chrome and the model are built.
            Invalidate();
            AppLog.Info($"startup: window={workspaceMs} ms (workspace), title={titleMs - workspaceMs} ms, " +
                $"shell={Program.StartupMs} ms");
            _bootTimer.Start();
        };
        Shown += (_, _) =>
        {
            if (!IsDisposed) _ = UpdateService.OnStartupAsync(this);
        };
        EnableFileDrop();
    }

    public Form HostForm => this;
    public ThemeMode ThemePreference => _themePref;

    ThreeDWorkspace IThreeDHost.ThreeDWorkspace => _threeD;
    ThreeDWorkspace ITitleHost.ThreeD => _threeD;

    /// <summary>
    /// Starts windowed at the configured percentage of the screen's width and
    /// height, clamped to the minimum window size, or maximized when requested
    /// or when the screen itself cannot fit the minimum size.
    /// </summary>
    internal static (Size Size, bool Maximized) InitialWindowFor(Rectangle screen, Size minimum, StartupWindowSettings? settings = null)
    {
        var s = (settings ?? StartupWindowSettings.Default).Normalized();
        if (s.Mode == StartupWindowMode.Maximized) return (Size.Empty, true);
        if (screen.Width < minimum.Width || screen.Height < minimum.Height) return (Size.Empty, true);
        var w = (int)Math.Round(screen.Width * s.WidthPercent / 100.0);
        var h = (int)Math.Round(screen.Height * s.HeightPercent / 100.0);
        return (new Size(Math.Max(minimum.Width, w), Math.Max(minimum.Height, h)), false);
    }

    private void ApplyInitialWindowSize()
    {
        var (size, maximized) = InitialWindowFor(Screen.PrimaryScreen.Bounds, MinimumSize, AppStore.LoadStartupWindow());
        if (maximized) WindowState = FormWindowState.Maximized;
        else Size = size;
    }

    internal void ApplyStartupWindowNow(StartupWindowSettings settings)
    {
        if (IsDisposed) return;
        settings = settings.Normalized();
        if (settings.Mode == StartupWindowMode.MinimizedToTray)
        {
            HideToTray();
            return;
        }
        var (size, maximized) = InitialWindowFor(Screen.PrimaryScreen.Bounds, MinimumSize, settings);
        if (maximized)
        {
            if (WindowState != FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
            return;
        }
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        var work = Screen.FromControl(this).WorkingArea;
        var x = Math.Clamp(Left + (Width - size.Width) / 2,
            work.Left, Math.Max(work.Left, work.Right - size.Width));
        var y = Math.Clamp(Top + (Height - size.Height) / 2,
            work.Top, Math.Max(work.Top, work.Bottom - size.Height));
        Bounds = new Rectangle(x, y, size.Width, size.Height);
    }

    public void ActivateWorkspace() => ActivateWorkspace(newDocument: true);

    /// <summary>Brings the 3D workspace up. <paramref name="newDocument"/> false skips the empty part a
    /// window started with a file would only throw away.</summary>
    private void ActivateWorkspace(bool newDocument)
    {
        if (_threeD.Ready)
        {
            ArrangeChrome();
            _title.RefreshThreeD();
            return;
        }
        ArrangeChrome();
        _threeD.Visible = true;
        _threeD.Activate(newDocument);
        _threeD.FocusViewport();
        _title.RefreshThreeD();
        _title.Invalidate();
        AppLog.Info("Workspace: 3D");
    }

    public void SetThreeDTitle(string name, bool modified)
    {
        _title.SetTitle(name, modified);
        Text = (modified ? "* " : "") + name + " - Bk3D";
        _title.RefreshThreeD();
    }

    public void FocusThreeDSearch() => _title.FocusThreeDSearch();

    public void Toast(string text) => _threeD.ShowInfoToast(text);

    public void ShowSettingsDialog()
    {
        var actions = new OptionsDialogActions(
            SetThemeMode, SetLanguage, GetThreeDSettings, ApplyThreeDSettings,
            SaveIdleTabSettings, SaveModuleShortcutSettings,
            ApplyStartupWindow: ApplyStartupWindowNow);
        OptionsDialog.Show(this, _themePref, actions);
    }

    public void ShowOptions() => ShowSettingsDialog();

    public void CloseDetachedSilently()
    {
        if (IsDisposed) return;
        _closeConfirmed = true;
        Close();
    }

    /// <summary>Closes the window as part of exiting the app.</summary>
    internal void CloseForExit()
    {
        if (IsDisposed) return;
        _closeConfirmed = true;
        Close();
    }

    internal bool HasUnsavedWork => _threeD.HasUnsavedWork;

    /// <summary>Closing the last window puts it away to the tray icon instead of exiting.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closeConfirmed && AppWindows.Current is { WindowCount: <= 1 })
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnFormClosing(e);
    }

    private void HideToTray()
    {
        Hide();
        AppWindows.Current?.ShowTrayHintOnce();
    }

    public void SetThemeMode(ThemeMode mode)
    {
        _themePref = mode;
        ThemeManager.Set(mode);
        ApplyTheme();
        AppStore.SaveTheme(mode);
    }

    public void SetLanguage(Lang lang)
    {
        if (AppWindows.Current is { } windows)
        {
            windows.SetLanguage(lang);
            return;
        }
        AppStore.SaveLanguage(lang);
        if (lang == Loc.Current) return;
        Loc.Set(lang);
        RefreshLanguage();
    }

    internal void RefreshLanguage()
    {
        _threeD.Invalidate();
        _title.RefreshThreeD();
        _title.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme.TitleBar(Handle, ThemeManager.Active.IsDark);
    }

    private void ApplyTheme()
    {
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        var theme = ThemeManager.Active;
        if (IsHandleCreated) NativeTheme.TitleBar(Handle, theme.IsDark);
        BackColor = theme.BgApp;
        _title.Invalidate();
        _threeD.OnAppThemeChanged();
        _title.RefreshThreeD();
    }

    /// <summary>Everything after the bare window: the chrome's layout, the workspace's activation and
    /// the file it was started with. Runs from the boot timer, so the window is already painted.</summary>
    private void FinishStartup()
    {
        if (IsDisposed || _startupFinished) return;
        _startupFinished = true;
        var mark = Program.StartupMs;
        var path = _startupPath;
        _startupPath = null;
        // The default empty part is dropped when a file is about to replace it: building it costs a
        // quarter of a second and it is emptied again before anyone can use it.
        ActivateWorkspace(newDocument: path is not { Length: > 0 });
        AppLog.Info($"startup: chrome_and_workspace={Program.StartupMs - mark} ms, " +
            $"visible={Program.StartupMs} ms");
        // The window was shown before its chrome existed, and a window shown that long ago can lose
        // the foreground it started with: claim it back now that there is something to look at.
        if (Visible) RestoreWindow();
        if (path is { Length: > 0 }) _ = _threeD.OpenFileAsync(path);
    }

    /// <summary>Bounds only: the workspace lays its own children out on activation, so before that
    /// this is all a first paint needs.</summary>
    private void ArrangeShell()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        var titleH = (int)Math.Ceiling(40 * s);
        _title.Visible = true;
        _title.SetBounds(0, 0, w, titleH);
        _threeD.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
        _threeD.BringToFront();
    }

    private void ArrangeChrome()
    {
        var s = ChromeStyle.Scale(this);
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        var titleH = (int)Math.Ceiling(40 * s);
        _title.Visible = true;
        _title.SetBounds(0, 0, w, titleH);
        _threeD.SetBounds(0, titleH, w, Math.Max(10, h - titleH));
        _threeD.BringToFront();
    }

    private void EnableFileDrop()
    {
        if (AllowDrop) return;
        AllowDrop = true;
        PreviewDragEnter += DragFilesOver;
        PreviewDragOver += DragFilesOver;
        PreviewDrop += DropFilesOnto;
    }

    private static bool HasDroppedFiles(System.Windows.DragEventArgs e) =>
        e.Data?.GetDataPresent(System.Windows.DataFormats.FileDrop) == true;

    private static void DragFilesOver(object sender, System.Windows.DragEventArgs e)
    {
        if (!HasDroppedFiles(e)) return;
        e.Effects = System.Windows.DragDropEffects.Copy;
        e.Handled = true;
    }

    private void DropFilesOnto(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data?.GetData(System.Windows.DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        foreach (var path in files)
        {
            if (AppWindows.Current is { } windows && windows.OpenFileFromShell(path)) continue;
            OpenFromShell(path);
        }
    }

    internal bool ActivateIfOpen(string path)
    {
        if (!_threeD.ActivatePath(path)) return false;
        ActivateWorkspace();
        return true;
    }

    internal bool OpenFromShell(string path)
    {
        if (string.IsNullOrEmpty(path) || !Program.IsSupportedPath(path)) return false;
        ActivateWorkspace();
        _ = _threeD.OpenFileAsync(path);
        return true;
    }

    internal void RestoreWindow()
    {
        if (IsDisposed) return;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        var hwnd = Hwnd;
        if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    internal void RefreshTitleChrome() => _title.Invalidate();

    private ThreeDSettings GetThreeDSettings()
    {
        if (_threeD is { Ready: true } workspace) return workspace.SettingsSnapshot;
        ThreeDDesktop.Install();
        return ThreeDWorkspace.LoadStoredSettings();
    }

    private void ApplyThreeDSettings(ThreeDSettings next)
    {
        if (_threeD is { Ready: true } workspace)
        {
            workspace.ApplyDialogSettings(next);
            return;
        }
        ThreeDDesktop.Install();
        ThreeDWorkspace.SaveStoredSettings(next);
    }

    private bool SaveIdleTabSettings(IReadOnlyDictionary<ModuleKind, int> minutes)
    {
        if (!AppStore.SaveIdleTabMinutes(minutes)) return false;
        if (minutes.TryGetValue(ModuleKind.ThreeD, out var value)) _threeD.SetIdleTabMinutes(value);
        return true;
    }

    private bool SaveModuleShortcutSettings(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        if (!AppStore.SaveModuleShortcuts(shortcuts)) return false;
        _threeD.ApplyShortcuts(AppStore.LoadModuleShortcuts()[ModuleKind.ThreeD]);
        _title.Invalidate();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_title.SearchFocused) return base.ProcessCmdKey(ref msg, keyData);
        if (_threeD.HandleKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ThemeManager.Changed -= ApplyTheme;
        try { _threeD.Dispose(); }
        catch (Exception ex) { AppLog.Warn("3D workspace could not be disposed cleanly.", ex); }
        base.OnFormClosed(e);
    }

    // Title bar host --------------------------------------------------------

    (string Label, Func<List<MenuItem>> Items)[] ITitleHost.TitleMenus() => _threeD.TitleMenus();

    List<TitleQuick> ITitleHost.TitleQuick(float width)
    {
        // Before the workspace is activated its command registry is empty, and the title bar is the
        // one thing painted first: it draws its menus without the quick buttons until then.
        if (!_threeD.Ready) return new List<TitleQuick>();
        var cmds = _threeD.Commands;
        var items = new List<TitleQuick>();
        void Add(string id)
        {
            var c = cmds.Get(id);
            if (c == null) return;
            var keys = c.Shortcut == null ? null : ThreeDCommandRegistry.FormatShortcut(c.Shortcut);
            var enabled = cmds.IsEnabled(id);
            var pressed = enabled && c.Checked != null && cmds.IsChecked(id);
            items.Add(new TitleQuick(id, c.Icon ?? ThreeDWorkspace.ThreeDIcon("settings"), c.Label, keys, enabled,
                () => { if (cmds.IsEnabled(id)) cmds.Run(id); }, pressed, c.Description));
        }
        Add("open");
        Add("closePart");
        Add("save");
        items.Add(TitleQuick.Sep());
        Add("undo");
        Add("redo");
        items.Add(TitleQuick.Sep());
        Add("rebuild");
        return items;
    }

    string ITitleHost.DocState => _threeD.Dirty ? "Edited" : _threeD.HasLocation ? "Saved" : "";

    bool ITitleHost.ShowWindowColor => AppWindows.Current is { WindowCount: > 1 };

    int ITitleHost.WindowColorIndex => WindowColorIndex;
}
