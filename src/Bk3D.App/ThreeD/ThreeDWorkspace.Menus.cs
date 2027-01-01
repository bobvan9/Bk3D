// Title bar menus: the port of buildMenus / recentMenu of app/actions.ts and
// app/taskpane.ts (AGPL-3.0-only). Item lists are rebuilt on every open so the
// enabled, checked and undo-label states are current.

using Bk3D.App.Chrome;
using Bk3D.Editor;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Platform;
using MenuItem = Bk3D.App.Chrome.MenuItem;

namespace Bk3D.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    internal (string Label, Func<List<MenuItem>> Items)[] TitleMenus()
    {
        MenuItem M(string id, Action<MenuItem>? extra = null)
        {
            var cmd = _commands.Get(id);
            var it = new MenuItem
            {
                Label = cmd?.Label ?? id,
                Icon = cmd?.Icon == null ? null : MenuIcon.FromName(cmd.Icon),
                Shortcut = cmd?.Shortcut == null ? null : ThreeDCommandRegistry.FormatShortcut(cmd.Shortcut),
                Disabled = cmd == null || !_commands.IsEnabled(id),
                Checked = cmd?.Checked != null && _commands.IsChecked(id),
                Action = () => _commands.Run(id),
            };
            extra?.Invoke(it);
            return it;
        }

        MenuItem Sub(string label, string icon, Func<List<MenuItem>> items) => new()
        {
            Label = label,
            Icon = MenuIcon.FromName(ThreeDIcon(icon)),
            Submenu = items(),
        };

        return new (string, Func<List<MenuItem>>)[]
        {
            ("File", () =>
            {
                var items = new List<MenuItem> { M("open"), M("closePart") };
                items.AddRange(new[]
                {
                    new MenuItem { Label = "Recent", Icon = MenuIcon.FromName(ThreeDIcon("files")), Submenu = RecentMenuItems() },
                    Sep(), M("save"), M("saveAs"), M("downloadPart"), Sep(),
                    M("importStep"), M("exportStep"), M("exportIges"), M("exportStl"), Sep(),
                    M("rename"), M("properties"),
                });
                return items;
            }),
            ("Edit", () =>
            {
                var store = _session.Store;
                return new List<MenuItem>
                {
                    M("undo", it => it.Label = store.CanUndo ? Loc.F("Undo {0}", store.UndoLabel) : Loc.T("Undo")),
                    M("redo", it => it.Label = store.CanRedo ? Loc.F("Redo {0}", store.RedoLabel) : Loc.T("Redo")),
                    Sep(), M("rebuild"), M("forceRebuild"), M("centerOrigin"), M("alignToXy"), M("rotateZ"),
                    M("scaleUp"), M("scaleDown"), M("scaleRatio"), Sep(),
                    M("appearance"), M("material"),
                };
            }),
            ("View", () => new List<MenuItem>
            {
                new() { Label = "Display", Icon = MenuIcon.FromName(ThreeDIcon("shadedEdges")), Submenu = DisplayMenuItems() },
                new() { Label = "Orientation", Icon = MenuIcon.FromName(ThreeDIcon("viewOrientation")), Submenu = ViewMenuItems() },
                M("zoomFit"), M("zoomIn"), M("zoomOut"), M("previousView"), M("perspective"), M("sectionView"), Sep(),
                new()
                {
                    Label = "Hide/Show", Icon = MenuIcon.FromName(ThreeDIcon("eye")),
                    Submenu = new[] { "showPlanes", "showOrigin", "showPmi", "envelopeBox" }
                        .Select(id => M(id)).ToList(),
                },
                new()
                {
                    Label = "Theme", Icon = MenuIcon.FromName(ThreeDIcon("system")),
                    Submenu = new[]
                    {
                        M("theme:system", it => it.Radio = true), M("theme:light", it => it.Radio = true),
                        M("theme:dark", it => it.Radio = true),
                    }.ToList(),
                },
            }),
            ("Assembly", () => new List<MenuItem>
            {
                M("assemblyOpenPart"), M("assemblyToggleVisible"), M("assemblyShowAll"), Sep(),
                M("assemblyExpandAll"), M("assemblyCollapseAll"), Sep(),
                M("assemblyBack"),
            }),
            ("Tools", () =>
            {
                var items = new List<MenuItem>
                {
                    Sub("Datum", "datumPlane", () => new List<MenuItem>
                    {
                        M("datumPlane"), M("datumAxis"), M("datumPoint"), Sep(), M("datumDefault"),
                    }),
                    Sub("Evaluate", "measure", () => new List<MenuItem>
                    {
                        M("measure"), M("quickMeasure"), M("envelopeBox"), Sep(),
                        M("measurePointToPoint"), M("measurePointToLine"), M("measurePointToFace"),
                        M("measureLineToLine"), M("measureLineToFace"), M("measureFaceToFace"),
                        M("measureRadius"), M("measureDiameter"), M("measureAngle"), Sep(),
                        M("massProperties"),
                    }),
                    Sep(),
                };
                items.Add(M("options"));
                return items;
            }),
            ("Help", () => new List<MenuItem>
            {
                M("shortcuts"),
                M("checkUpdates"),
                Sep(), M("about"),
            }),
        };
    }

    private List<MenuItem> RecentMenuItems()
    {
        var parts = Files.RecentParts();
        if (parts.Count == 0) return new List<MenuItem> { new() { Label = "No recent parts", Disabled = true } };
        return parts.Take(10).Select(r => new MenuItem
        {
            Label = Loc.T(r.Name) + "  (" + Loc.T(Files.LocationLabel(r.Location)) + ")",
            Icon = MenuIcon.FromName(ThreeDIcon("device")),
            Action = () => { _ = OpenLocationAsync(r.Location, r.Name); },
        }).ToList();
    }
}
