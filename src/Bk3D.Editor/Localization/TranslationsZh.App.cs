// Simplified Chinese display texts for the app shell: color dialog, open and
// new-window messages, version label and standard message box buttons.

namespace Bk3D.Editor;

public static partial class TranslationsZh
{
    private static void AddApp(Dictionary<string, string> m)
    {
        // File dialogs and color picker.
        m["Select color"] = "选择颜色";
        m["Open 3D file"] = "打开 3D 文件";

        // Window and shell messages.
        m["Could not open a new window."] = "无法打开新窗口。";
        m["Could not detach the window."] = "无法将窗口分离到新窗口。";
        m["New window"] = "新建窗口";
        m["Version {0}"] = "版本 {0}";

        // Options language name and property labels.
        m["English"] = "英语";
        m["color"] = "颜色";

        // Message box buttons.
        m["Retry"] = "重试";
        m["Abort"] = "中止";
        m["Ignore"] = "忽略";
    }
}
