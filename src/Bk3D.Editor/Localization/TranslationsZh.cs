// Simplified Chinese display texts. Keys are the reference's English strings
// exactly as the ported code emits them; values replace them at paint/log
// time when the UI language is Chinese (see Loc).

namespace Bk3D.Editor;

public static partial class TranslationsZh
{
    public static readonly Dictionary<string, string> Map = Build();

    private static Dictionary<string, string> Build()
    {
        var m = new Dictionary<string, string>(StringComparer.Ordinal);
        AddRibbon(m);
        AddChrome(m);
        AddDialogs(m);
        AddApp(m);
        AddUpdate(m);
        AddThreeD(m);
        return m;
    }

    // Ribbon labels, command labels, tab and panel titles.
    private static void AddRibbon(Dictionary<string, string> m)
    {
        m["Center"] = "圆心";
        m["Copy"] = "复制";
        m["Diameter"] = "直径";
        m["Display"] = "显示";
        m["Distance"] = "距离";
        m["Expand the ribbon"] = "展开功能区";
        m["Help"] = "帮助";
        m["Home"] = "常用";
        m["Insert"] = "插入";
        m["Measure"] = "测量";
        m["Datum"] = "基准";
        m["Minimize the ribbon"] = "最小化功能区";
        m["Navigate"] = "导航";
        m["Offset"] = "偏移";
        m["Open"] = "打开";
        m["Pan"] = "平移";
        m["Radius"] = "半径";
        m["Redo"] = "重做";
        m["Save"] = "保存";
        m["Save as"] = "另存为";
        m["Scale"] = "缩放";
        m["Settings"] = "设置";
        m["Shortcuts"] = "快捷键";
        m["Undo"] = "放弃";
        m["Units"] = "单位";
        m["View"] = "视图";
        m["Zoom In"] = "放大";
        m["Zoom Out"] = "缩小";
        m["Close"] = "关闭";
    }

    // Title bar and workspace window tabs.
    private static void AddChrome(Dictionary<string, string> m)
    {
        m["Close all"] = "关闭所有";
        m["Close {0}"] = "关闭 {0}";
        m["Dark"] = "深色";
        m["Edited"] = "已修改";
        m["Light"] = "浅色";
        m["Open in new window"] = "在新窗口中打开";
        m["Search commands"] = "搜索命令";
        m["System"] = "系统";
        m["Theme: {0}"] = "主题: {0}";
    }
}
