// Options dialog: General (language, startup window, logs), Theme and 3D
// settings in the shared navigation-rail layout. Only the options the
// standalone Bk3D app needs.

using System.Globalization;
using Bk3D.Editor;
using Bk3D.ThreeD.Model;
using ThreeDSettings = Bk3D.ThreeD.App.Settings;

namespace Bk3D.App.Chrome;

internal sealed record OptionsDialogActions(
    Action<ThemeMode> SetTheme,
    Action<Lang> SetLanguage,
    Func<ThreeDSettings> GetThreeD,
    Action<ThreeDSettings> SetThreeD,
    Func<IReadOnlyDictionary<ModuleKind, int>, bool>? SaveIdleTabMinutes = null,
    Func<IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>, bool>? SaveModuleShortcuts = null,
    Action<StartupWindowSettings>? ApplyStartupWindow = null);

internal sealed class OptionsDialog : ShellDialog
{
    private readonly OptionsDialogActions _actions;
    private readonly RadioButton _system, _light, _dark;
    private readonly RadioButton _langEn, _langZh;
    private readonly StartupWindowSettings _startupInitial;
    private readonly RadioButton _startupPercent, _startupMaximized, _startupTray;
    private readonly TextBox _startupWidth, _startupHeight;
    private readonly RadioButton _startupApplyNow, _startupApplyNextLaunch;
    private readonly Label _startupSizeLabel;
    private bool _startupApplyChoiceChanged;
    private StartupWindowSettings? _startupWindowToApply;
    private readonly ComboBox _units, _quality;
    private readonly CheckBox _zoom;
    private readonly SettingsFrame _frame;
    private readonly Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyBox>> _shortcutBoxes = new();
    private readonly Dictionary<ModuleKind, TextBox> _idleTabMinutes = new();
    private readonly Dictionary<ModuleKind, int> _moduleTabIndex = new();

    internal StartupWindowSettings? StartupWindowToApply => _startupWindowToApply;

    private OptionsDialog(ThemeMode theme, OptionsDialogActions actions)
        : base("Options", 580)
    {
        _actions = actions;
        var savedShortcuts = AppStore.LoadModuleShortcuts();
        var t = ThemeManager.Active;
        BackColor = t.BgApp;
        ForeColor = t.Fg;

        _langEn = Dlg.Radio("English", Loc.Current == Lang.En);
        _langZh = Dlg.Radio("简体中文", Loc.Current == Lang.Zh);
        var langRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        langRow.Controls.Add(_langEn);
        langRow.Controls.Add(_langZh);
        var langHint = SettingsUi.Hint("Takes effect when you click OK.", SettingsUi.CardInnerWidth);
        var openAppLogs = Dlg.SmallButton("Open app log folder");
        openAppLogs.Click += (_, _) => OpenLogFolder(service: false);
        var openServiceLogs = Dlg.SmallButton("Open service log folder");
        openServiceLogs.Click += (_, _) => OpenLogFolder(service: true);
        var logsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0),
        };
        logsRow.Controls.Add(openAppLogs);
        logsRow.Controls.Add(openServiceLogs);
        var logsHint = SettingsUi.Hint(LogsHint, SettingsUi.CardInnerWidth);

        _startupInitial = AppStore.LoadStartupWindow().Normalized();
        var physical = Screen.PrimaryPhysicalSize();
        var resolutionLabel = Dlg.Label(Loc.F("Screen resolution: {0} × {1}", physical.Width, physical.Height));
        resolutionLabel.Margin = new Padding(0, 0, 0, 4);
        _startupPercent = Dlg.Radio("By screen percentage", _startupInitial.Mode == StartupWindowMode.Percent);
        _startupMaximized = Dlg.Radio("Maximized", _startupInitial.Mode == StartupWindowMode.Maximized);
        _startupTray = Dlg.Radio("Minimized to the tray", _startupInitial.Mode == StartupWindowMode.MinimizedToTray);
        var startupModeRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 4),
        };
        startupModeRow.Controls.Add(_startupPercent);
        startupModeRow.Controls.Add(_startupMaximized);
        startupModeRow.Controls.Add(_startupTray);
        _startupWidth = Dlg.Input(FormatPercent(_startupInitial.WidthPercent), 110);
        _startupWidth.Margin = new Padding(0, 2, 12, 2);
        _startupHeight = Dlg.Input(FormatPercent(_startupInitial.HeightPercent), 110);
        _startupHeight.Margin = new Padding(0, 2, 0, 2);
        var widthCaption = Dlg.Label("Width", muted: true);
        widthCaption.Margin = new Padding(0, 6, 8, 0);
        var heightCaption = Dlg.Label("Height", muted: true);
        heightCaption.Margin = new Padding(0, 6, 8, 0);
        var startupPercentRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0),
        };
        startupPercentRow.Controls.Add(widthCaption);
        startupPercentRow.Controls.Add(_startupWidth);
        startupPercentRow.Controls.Add(heightCaption);
        startupPercentRow.Controls.Add(_startupHeight);
        var startupPercentField = SettingsUi.Field("Percentage (%)", startupPercentRow, null, out _);
        _startupSizeLabel = Dlg.Label("", muted: true);
        _startupSizeLabel.Margin = new Padding(0, 2, 0, 2);
        _startupApplyNow = Dlg.Radio("Apply now (adjust the current window)", true);
        _startupApplyNextLaunch = Dlg.Radio("On next app launch (keep the current window unchanged)", false);
        var startupApplyLabel = Dlg.Label("When to apply", muted: true);
        startupApplyLabel.Margin = new Padding(0, 0, 0, 2);
        var startupApplyRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 2),
        };
        startupApplyRow.Controls.Add(_startupApplyNow);
        startupApplyRow.Controls.Add(_startupApplyNextLaunch);
        _startupApplyNow.CheckedChanged += (_, _) => _startupApplyChoiceChanged = true;
        _startupApplyNextLaunch.CheckedChanged += (_, _) => _startupApplyChoiceChanged = true;
        var startupWindowHint = SettingsUi.Hint(
            "Used when Bk3D opens its main window. Minimized to the tray applies only when no file is opened; files opened from Explorer or the command line still open a window. New windows opened from a tab (Open in new window) follow the same percentage. If the percentage is smaller than the minimum window size, the window opens at the minimum size instead.",
            SettingsUi.CardInnerWidth);
        _startupPercent.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupMaximized.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupTray.CheckedChanged += (_, _) => UpdateStartupWindowControls();
        _startupWidth.TextChanged += (_, _) => UpdateStartupWindowPreview();
        _startupHeight.TextChanged += (_, _) => UpdateStartupWindowPreview();
        UpdateStartupWindowControls();

        var pageGeneral = SettingsUi.Page(
            SettingsUi.PageHeader("General", "Language, startup and log folders."),
            SettingsUi.Card("Language", langRow, langHint),
            SettingsUi.Card("Startup window", resolutionLabel, startupModeRow, startupPercentField, _startupSizeLabel,
                SettingsUi.Divider(8, 8), startupApplyLabel, startupApplyRow, startupWindowHint),
            SettingsUi.Card("Logs", logsRow, logsHint));

        _system = Dlg.Radio("System", theme == Bk3D.App.Chrome.ThemeMode.System);
        _light = Dlg.Radio("Light", theme == Bk3D.App.Chrome.ThemeMode.Light);
        _dark = Dlg.Radio("Dark", theme == Bk3D.App.Chrome.ThemeMode.Dark);
        var themeRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
        foreach (var rb in new[] { _system, _light, _dark }) themeRow.Controls.Add(rb);
        var themeHint = SettingsUi.Hint("System follows the device setting.", SettingsUi.CardInnerWidth);
        var pageTheme = SettingsUi.Page(
            SettingsUi.PageHeader("Theme", "Choose how the application window looks."),
            SettingsUi.Card("Theme", themeRow, themeHint));

        var threeD = actions.GetThreeD();
        _units = Dlg.Combo(
            Units.UNIT_SYSTEMS.Values.Select(u => new ComboOption(u.Id.ToString(), u.Label)),
            threeD.DefaultUnits);
        _quality = Dlg.Combo(new[]
        {
            new ComboOption(0, "Fast (coarse tessellation)"),
            new ComboOption(1, "Normal"),
            new ComboOption(2, "Fine (smooth curves)"),
        }, threeD.Quality);
        _zoom = Dlg.Check("Reverse mouse wheel zoom direction", threeD.InvertZoom);
        var page3D = SettingsUi.Page(
            SettingsUi.PageHeader("3D", "Default units, image quality and zoom direction."),
            SettingsUi.Card("Display",
                SettingsUi.Field("Default units", _units, null, out _),
                SettingsUi.Field("Image quality", _quality, null, out _),
                _zoom),
            ModuleShortcutsCard(ModuleKind.ThreeD, savedShortcuts),
            IdleTabsCard(ModuleKind.ThreeD));

        var workHeight = Screen.PrimaryScreen?.WorkingArea.Height ?? 900;
        var frameHeight = Math.Clamp(workHeight - 190, 420, 680);
        _frame = new SettingsFrame(SettingsUi.FrameWidth, frameHeight);
        _frame.AddPage("General", "sliders", pageGeneral);
        _frame.AddPage("Theme", "palette", pageTheme);
        _moduleTabIndex[ModuleKind.ThreeD] = _frame.TabCount;
        _frame.AddPage("3D", "layers", page3D);
        Add(_frame);
        Action("Cancel", primary: false);
        Action("OK", primary: true, Apply);
    }

    public static void Show(IWin32Window? owner, ThemeMode theme, OptionsDialogActions actions)
    {
        using var dlg = new OptionsDialog(theme, actions);
        if (owner == null) dlg.StartPosition = FormStartPosition.CenterScreen;
        dlg.ShowDialog(owner);
        if (dlg.StartupWindowToApply is { } startupWindow)
            actions.ApplyStartupWindow?.Invoke(startupWindow);
    }

    private static HotkeyBox NewHotkeyBox(HotkeyGesture current, HotkeyGesture fallback) =>
        new(current, fallback) { Margin = new Padding(0), Dock = DockStyle.Top, Height = 24 };

    private static Button NewHotkeyResetButton(HotkeyBox box, HotkeyGesture fallback)
    {
        var button = Dlg.SmallButton("Reset");
        button.Margin = new Padding(6, 0, 0, 0);
        button.Height = 24;
        button.Click += (_, _) => box.Gesture = fallback;
        return button;
    }

    private static TableLayoutPanel HotkeyRow(Control box, Control reset)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 3, 0, 3),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.Controls.Add(box, 0, 0);
        row.Controls.Add(reset, 1, 0);
        return row;
    }

    private SettingsCard ModuleShortcutsCard(
        ModuleKind module,
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> saved)
    {
        var boxes = new Dictionary<ModuleShortcutAction, HotkeyBox>();
        _shortcutBoxes[module] = boxes;
        var rows = new List<Control>();
        saved.TryGetValue(module, out var current);
        foreach (var action in ModuleShortcuts.ActionsFor(module))
        {
            var fallback = ModuleShortcuts.Default(module, action);
            var gesture = current != null && current.TryGetValue(action, out var configured) && configured.IsValid
                ? configured
                : fallback;
            var box = NewHotkeyBox(gesture, fallback);
            boxes[action] = box;
            rows.Add(SettingsUi.Field(ModuleShortcuts.Label(action), HotkeyRow(box, NewHotkeyResetButton(box, fallback)),
                null, out _));
        }
        rows.Add(SettingsUi.Hint(
            "Click the box and press a new key combination. Reset restores the default; shortcuts must be different.",
            SettingsUi.CardInnerWidth));
        return SettingsUi.Card("Shortcuts", rows.ToArray());
    }

    private SettingsCard IdleTabsCard(ModuleKind module)
    {
        var minutes = AppStore.LoadIdleTabMinutes(module);
        var box = Dlg.Input(minutes.ToString(CultureInfo.InvariantCulture), 120);
        _idleTabMinutes[module] = box;
        return SettingsUi.Card("Tabs",
            SettingsUi.Field("Auto-close inactive tabs (minutes)", box,
                "Tabs that have not been active for this many minutes close automatically to save memory. Set 0 to keep them open; tabs with unsaved changes are never closed automatically.",
                out _, fill: false));
    }

    private static int ReadIdleTabMinutes(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
            return AppStore.DefaultIdleTabMinutes;
        return AppStore.NormalizeIdleTabMinutes(minutes);
    }

    private void OpenLogFolder(bool service)
    {
        bool opened = service ? AppInfo.OpenServiceLogFolder() : AppInfo.OpenLogFolder();
        if (!opened)
            MessageBox.Show(this, Loc.T("Could not open the log folder."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private const string LogsHint =
        "App logs (app.log and crash reports) are kept in your user folder. Service logs share one logs folder that standard users can open read-only without administrator approval.";

    private static string FormatPercent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static bool TryParseStartupPercent(string text, out double percent) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out percent) &&
        double.IsFinite(percent) &&
        percent >= StartupWindowSettings.MinPercent &&
        percent <= StartupWindowSettings.MaxPercent;

    private void UpdateStartupWindowControls()
    {
        var editPercent = _startupPercent.Checked;
        _startupWidth.Enabled = editPercent;
        _startupHeight.Enabled = editPercent;
        UpdateStartupWindowPreview();
    }

    private void UpdateStartupWindowPreview()
    {
        if (_startupMaximized.Checked)
        {
            _startupSizeLabel.Text = Loc.T("Starts maximized.");
            return;
        }
        if (_startupTray.Checked)
        {
            _startupSizeLabel.Text = Loc.T("Starts minimized to the tray.");
            return;
        }
        if (!TryParseStartupPercent(_startupWidth.Text, out var widthPercent) ||
            !TryParseStartupPercent(_startupHeight.Text, out var heightPercent))
        {
            _startupSizeLabel.Text = Loc.T("Enter a width and height percentage between 10 and 100.");
            return;
        }
        var physical = Screen.PrimaryPhysicalSize();
        _startupSizeLabel.Text = Loc.F(
            "Startup size: {0} × {1}",
            (int)Math.Round(physical.Width * widthPercent / 100.0),
            (int)Math.Round(physical.Height * heightPercent / 100.0));
    }

    private bool Apply()
    {
        _startupWindowToApply = null;
        var startupWidth = _startupInitial.WidthPercent;
        var startupHeight = _startupInitial.HeightPercent;
        if (_startupPercent.Checked)
        {
            if (!TryParseStartupPercent(_startupWidth.Text, out startupWidth) ||
                !TryParseStartupPercent(_startupHeight.Text, out startupHeight))
            {
                MessageBox.Show(this, Loc.T("Enter a width and height percentage between 10 and 100."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _frame.Select(0);
                _startupWidth.Focus();
                return false;
            }
        }
        else
        {
            if (TryParseStartupPercent(_startupWidth.Text, out var validWidth)) startupWidth = validWidth;
            if (TryParseStartupPercent(_startupHeight.Text, out var validHeight)) startupHeight = validHeight;
        }
        var startupMode = _startupMaximized.Checked ? StartupWindowMode.Maximized
            : _startupTray.Checked ? StartupWindowMode.MinimizedToTray
            : StartupWindowMode.Percent;
        var startupWindow = new StartupWindowSettings(startupMode, startupWidth, startupHeight).Normalized();

        var shortcuts = new Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>();
        foreach (var (module, boxes) in _shortcutBoxes)
        {
            var moduleShortcuts = new Dictionary<ModuleShortcutAction, HotkeyGesture>();
            var seen = new HashSet<HotkeyGesture>();
            foreach (var (action, box) in boxes)
            {
                var gesture = box.Gesture;
                if (!gesture.IsValid)
                {
                    MessageBox.Show(this, Loc.T("A shortcut needs Ctrl, Alt or Win plus another key."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (_moduleTabIndex.TryGetValue(module, out var invalidTab)) _frame.Select(invalidTab);
                    return false;
                }
                if (!seen.Add(gesture))
                {
                    MessageBox.Show(this, Loc.T("Shortcuts must be different."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (_moduleTabIndex.TryGetValue(module, out var duplicateTab)) _frame.Select(duplicateTab);
                    return false;
                }
                moduleShortcuts[action] = gesture;
            }
            shortcuts[module] = moduleShortcuts;
        }

        var current = _actions.GetThreeD();
        var next = current with
        {
            DefaultUnits = Dlg.SelectedValue<string>(_units) ?? current.DefaultUnits,
            Quality = _quality.SelectedItem is ComboOption q && q.Value is int quality ? quality : current.Quality,
            InvertZoom = _zoom.Checked,
        };

        if (startupWindow != _startupInitial)
        {
            if (!AppStore.SaveStartupWindow(startupWindow))
            {
                MessageBox.Show(this, Loc.T("Could not save the startup window setting."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _frame.Select(0);
                return false;
            }
        }

        if (_idleTabMinutes.Count > 0)
        {
            var minutes = new Dictionary<ModuleKind, int>();
            foreach (var (module, input) in _idleTabMinutes) minutes[module] = ReadIdleTabMinutes(input.Text);
            var saveIdleTabs = _actions.SaveIdleTabMinutes ?? AppStore.SaveIdleTabMinutes;
            if (!saveIdleTabs(minutes))
            {
                MessageBox.Show(this, Loc.T("Could not save the tab settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        if (_shortcutBoxes.Count > 0)
        {
            var saveShortcuts = _actions.SaveModuleShortcuts ?? AppStore.SaveModuleShortcuts;
            if (!saveShortcuts(shortcuts))
            {
                MessageBox.Show(this, Loc.T("Could not save the shortcut settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        _actions.SetLanguage(_langZh.Checked ? Lang.Zh : Lang.En);
        _actions.SetTheme(_system.Checked ? Bk3D.App.Chrome.ThemeMode.System : _light.Checked ? Bk3D.App.Chrome.ThemeMode.Light : Bk3D.App.Chrome.ThemeMode.Dark);
        _actions.SetThreeD(next);
        if (_startupApplyNow.Checked && (startupWindow != _startupInitial || _startupApplyChoiceChanged))
            _startupWindowToApply = startupWindow;
        return true;
    }
}
