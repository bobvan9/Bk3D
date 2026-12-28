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

    private static void AddUpdate(Dictionary<string, string> m)
    {
        m["Check for updates..."] = "检查更新...";
        m["Software Update"] = "软件更新";
        m["What's New"] = "更新内容";
        m["Bk3D {0} is available"] = "发现新版本 {0}";
        m["You have version {0}"] = "当前版本：{0}";
        m["Visit the release page for details."] = "请前往发布页面查看详细信息。";
        m["Skip This Version"] = "跳过此版本";
        m["Later"] = "稍后";
        m["Update Now"] = "立即更新";
        m["Updated to Bk3D {0}"] = "已更新到 Bk3D {0}";
        m["Previous version: {0}"] = "之前版本：{0}";
        m["Thanks for updating."] = "感谢更新。";
        m["This update includes improvements and fixes."] = "本次更新包含多项改进与修复。";
        m["Bk3D is up to date"] = "已是最新版本";
        m["Could not check for updates"] = "检查更新失败";
        m["The update could not be installed"] = "无法安装更新";
        m["Check your network connection and try again."] = "请检查网络连接后重试。";
        m["The request timed out."] = "请求超时。";
        m["A new version of Bk3D has been released. Bk3D will exit, reinstall the new version, and start again automatically after installation."] =
            "有新版本发布了。软件将退出并重新安装新版，安装完成后会自动重新启动。";
        m["Installing in {0} seconds..."] = "{0} 秒后将自动退出并安装新版…";
        m["Downloading the new version. Keep Bk3D open; installation will start automatically when the download finishes."] =
            "正在下载新版本安装包。请保持 Bk3D 打开，下载完成后会自动提示安装。";
        m["Downloading update..."] = "正在下载更新…";
        m["Downloading update... {0}% ({1} / {2})"] = "正在下载更新… {0}%（{1} / {2}）";
        m["Save your changes before updating Bk3D."] = "当前有未保存的文档，请先保存后再更新 Bk3D。";
        m["An update is already in progress."] = "已有更新正在进行中，请稍候。";
        m["The elevation prompt was declined."] = "已取消管理员授权，无法启动安装程序。";
        m["Show main window"] = "显示主窗口";
        m["Exit"] = "退出";
        m["Bk3D is still running in the notification area. Right-click the tray icon to exit."] =
            "Bk3D 仍在后台运行。右键单击托盘图标可退出。";
    }
}
