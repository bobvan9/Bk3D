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

        // Options: language, theme, tabs and shortcuts.
        m["Angle"] = "角度";
        m["Language"] = "语言";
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
