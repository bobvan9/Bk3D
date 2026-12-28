// Simplified Chinese for the application dialogs (dialog titles, labels,
// options, hints and messages).

namespace Bk3D.Editor;

public static partial class TranslationsZh
{
    private static void AddDialogs(Dictionary<string, string> m)
    {
        // Shared buttons and labels.
        m["Cancel"] = "取消";
        m["OK"] = "确定";
        m["Delete"] = "删除";
        m["Current"] = "当前";

        // Options: language, startup window, theme, tabs and shortcuts.
        m["Angle"] = "角度";
        m["Language"] = "语言";
        m["Language, startup and log folders."] = "语言、启动与日志文件夹。";
        m["Startup window"] = "启动窗口";
        m["Screen resolution: {0} × {1}"] = "本机分辨率：{0} × {1}";
        m["By screen percentage"] = "按屏幕百分比";
        m["Maximized"] = "最大化";
        m["Minimized to the tray"] = "最小化到托盘";
        m["Width"] = "宽度";
        m["Height"] = "高度";
        m["Percentage (%)"] = "百分比 (%)";
        m["Startup size: {0} × {1}"] = "启动窗口大小：{0} × {1}";
        m["Starts maximized."] = "以最大化启动。";
        m["Starts minimized to the tray."] = "以最小化到托盘启动。";
        m["Apply now (adjust the current window)"] = "马上启用（调整现有窗口）";
        m["On next app launch (keep the current window unchanged)"] = "下次软件启动时启用（现有窗口不变）";
        m["When to apply"] = "生效时机";
        m["Used when Bk3D opens its main window. Minimized to the tray applies only when no file is opened; files opened from Explorer or the command line still open a window. New windows opened from a tab (Open in new window) follow the same percentage. If the percentage is smaller than the minimum window size, the window opens at the minimum size instead."] =
            "打开 Bk3D 主窗口时使用。仅“最小化到托盘”在未打开文件时生效；从资源管理器或命令行打开文件时仍会打开窗口。从标签页“在新窗口中打开”的新窗口也遵循相同的百分比；若百分比换算后的窗口小于最小尺寸，则按最小尺寸打开。";
        m["Enter a width and height percentage between 10 and 100."] = "请输入 10 到 100 之间的宽度和高度百分比。";
        m["Could not save the startup window setting."] = "无法保存启动窗口设置。";
        m["Logs"] = "日志";
        m["Open app log folder"] = "打开应用日志文件夹";
        m["Open service log folder"] = "打开服务日志文件夹";
        m["Could not open the log folder."] = "无法打开日志文件夹。";
        m["App logs (app.log and crash reports) are kept in your user folder. Service logs share one logs folder that standard users can open read-only without administrator approval."] =
            "应用日志（app.log 与崩溃报告）保存在当前用户目录；服务日志统一保存在共享 logs 文件夹，普通用户无需管理员权限即可只读打开。";
        m["Takes effect when you click OK."] = "单击“确定”后生效。";
        m["System follows the device setting."] = "系统跟随设备设置。";
        m["Theme"] = "主题";
        m["Shortcut"] = "快捷键";
        m["Press a shortcut..."] = "请按下快捷键…";
        m["Reset"] = "恢复默认";
        m["Include Ctrl, Alt or Win."] = "需同时按下 Ctrl、Alt 或 Win。";
        m["A shortcut needs Ctrl, Alt or Win plus another key."] = "快捷键需包含 Ctrl、Alt 或 Win 加另一个按键。";
        m["Choose how the application window looks."] = "选择应用窗口的外观。";
        m["Default units, image quality and zoom direction."] = "默认单位、图像质量与缩放方向。";
        m["Tabs"] = "标签页";
        m["Auto-close inactive tabs (minutes)"] = "自动关闭未激活标签页（分钟）";
        m["Tabs that have not been active for this many minutes close automatically to save memory. Set 0 to keep them open; tabs with unsaved changes are never closed automatically."] =
            "标签页超过此分钟数未被激活时会自动关闭以节约内存。设为 0 则不自动关闭；有未保存更改的标签页永远不会自动关闭。";
        m["Could not save the tab settings."] = "无法保存标签页设置。";
        m["Shortcuts must be different."] = "快捷键不能相同。";
        m["Could not save the shortcut settings."] = "无法保存快捷键设置。";
        m["Click the box and press a new key combination. Reset restores the default; shortcuts must be different."] =
            "点击输入框后按下新的快捷键组合；点击“恢复默认”可还原。快捷键不能重复。";

        // Display and appearance labels.
        m["Color"] = "颜色";
        m["Background"] = "背景";
        m["White"] = "白色";
        m["Display"] = "显示";
        m["Orientation"] = "方向";
    }
}
