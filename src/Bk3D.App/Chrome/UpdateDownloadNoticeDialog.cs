using Bk3D.App.ThreeD;
using Bk3D.Editor;
using Bk3D.Update;

namespace Bk3D.App.Chrome;

/// <summary>
/// Non-dismissible progress notice shown as soon as the automatic updater detects
/// a newer release. It stays visible while the installer downloads so the user
/// knows to keep Bk3D open; the countdown notice replaces it once the package is
/// verified.
/// </summary>
internal sealed class UpdateDownloadNoticeDialog : ThreeDFormDialog
{
    private readonly string _heading;
    private readonly string _sub;
    private readonly string _message;
    private readonly RectangleF _iconRect = new(0, 0, 52, 52);
    private RectangleF _headingRect, _subRect, _messageRect, _progressRect, _progressTextRect;
    private long _received;
    private long _total;
    private System.Windows.Forms.Timer? _timer;

    private UpdateDownloadNoticeDialog(string version, long received, long total)
        : base(Loc.T("Software Update"), wide: false)
    {
        _heading = Loc.F("Bk3D {0} is available", version);
        _sub = Loc.F("You have version {0}", AppInfo.VersionText);
        _message = Loc.T("Downloading the new version. Keep Bk3D open; installation will start automatically when the download finishes.");
        _received = received;
        _total = total;
        ThreeDTheme.SyncChoice(ThemeManager.Mode);
        BackColor = ThreeDTheme.Color("--panel");
        Icon = AppIcon.Small;
        Topmost = true;
        ShowInTaskbar = true;
        AccessibleName = _heading;
    }

    public static UpdateDownloadNoticeDialog For(ReleaseInfo release) =>
        new(release.Version, 0, release.AssetSize);

    protected override bool Dismissible => false;

    public void CloseNotice()
    {
        if (!IsDisposed && !IsFinished) Finish(null);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!IsFinished) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void OnDialogShown()
    {
        SyncStatus();
        _timer = new System.Windows.Forms.Timer { Interval = 200 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Activate();
    }

    protected override void OnDialogClosed()
    {
        StopTimer();
    }

    private void Tick()
    {
        if (IsDisposed) return;
        var status = UpdateService.AutoStatus;
        if (status.Phase != AutoUpdatePhase.Downloading)
        {
            StopTimer();
            Finish(null);
            return;
        }
        if (SyncStatus()) Invalidate();
    }

    private bool SyncStatus()
    {
        var status = UpdateService.AutoStatus;
        if (status.Received == _received && status.Total == _total) return false;
        _received = status.Received;
        _total = status.Total;
        return true;
    }

    private void StopTimer()
    {
        var timer = _timer;
        _timer = null;
        timer?.Stop();
        timer?.Dispose();
    }

    protected override void LayoutBody(UiGraphics g, float contentW)
    {
        _headingRect = new RectangleF(66, 3, Math.Max(0, contentW - 66), 24);
        _subRect = new RectangleF(66, 29, Math.Max(0, contentW - 66), 18);
        var font = ChromeStyle.Ui(13);
        var messageH = (float)Math.Ceiling(WpfText.WrappedHeight(_message, font, Math.Max(1, Math.Floor(contentW))));
        var y = 52 + 12f;
        _messageRect = new RectangleF(0, y, contentW, messageH + 1);
        y += messageH + 1 + 12f;
        _progressRect = new RectangleF(0, y, contentW, 8);
        y += 8 + 10f;
        _progressTextRect = new RectangleF(0, y, contentW, 20);
        y += 20;
        ContentH = y;
    }

    private string ProgressText()
    {
        if (_total <= 0) return Loc.T("Downloading update...");
        var percent = (int)Math.Clamp(_received * 100 / _total, 0, 100);
        return Loc.F("Downloading update... {0}% ({1} / {2})", percent, Megabytes(_received), Megabytes(_total));
    }

    private static string Megabytes(long bytes) => $"{bytes / (1024.0 * 1024.0):0.0} MB";

    protected override void PaintBody(UiGraphics g)
    {
        AppIcon.Draw(g, ViewRect(_iconRect));
        ChromeStyle.Text(g, _heading, ChromeStyle.Ui(15, bold: true), ThreeDTheme.Color("--text"),
            ViewRect(_headingRect), StringAlignment.Near, ellipsis: false);
        ChromeStyle.Text(g, _sub, ChromeStyle.Ui(12), ThreeDTheme.Color("--text-2"),
            ViewRect(_subRect), StringAlignment.Near, ellipsis: false);
        var mr = ViewRect(_messageRect);
        ChromeStyle.Text(g, _message, ChromeStyle.Ui(13), ThreeDTheme.Color("--text-2"),
            new RectangleF(mr.X, mr.Y, mr.Width, mr.Height + 6), StringAlignment.Near, wrap: true, ellipsis: false);
        var track = ViewRect(_progressRect);
        ChromeStyle.Fill(g, track, 4, ThreeDTheme.Color("--border"));
        var ratio = _total > 0 ? Math.Clamp((float)_received / _total, 0f, 1f) : 0f;
        if (ratio > 0)
            ChromeStyle.Fill(g, new RectangleF(track.X, track.Y, Math.Max(8f, track.Width * ratio), track.Height),
                4, ThreeDTheme.Color("--accent"));
        var pr = ViewRect(_progressTextRect);
        ChromeStyle.Text(g, ProgressText(), ChromeStyle.Ui(13, bold: true), ThreeDTheme.Color("--accent"),
            pr, StringAlignment.Near, ellipsis: false);
    }
}
