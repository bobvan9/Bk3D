// The 3D view of the 3D workspace: hosts the software renderer and
// ports the camera, picking and overlay drawing that viewport.ts does over
// WebGL (orbit, pan, zoom, standard views, hover and selection).

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using Bk3D.App.Chrome;
using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;
using FormattedText = System.Windows.Media.FormattedText;

namespace Bk3D.App.ThreeD;

/// <summary>A pointer event in viewport pixels, with the view ray (viewport.ts VPEvent).</summary>
internal sealed class VPEvent
{
    public double X, Y;
    public int Button;
    public bool Shift, Ctrl, Alt;
    public Vec3 RayO, RayD;
    public string PointerType = "mouse";
    /// <summary>"pointerdown" | "pointermove" | "pointerup" | "pointercancel".</summary>
    public string NativeType = "pointermove";
}

internal sealed class ThreeDViewport : Control
{
    private enum GestureKind { None, Pending, Orbit, Pan, Zoom, Rubber }

    private sealed class PlaneVis
    {
        public string Key = "";
        public SelItem Item = null!;
        public Frame Frame;
        public double Half;
    }

    private sealed class LinearLayout
    {
        public PointF A, B, U, N;
        public float D, Along, Length, TextAngle;
    }

    private sealed class AnnotationLayout
    {
        public int Index;
        public MeasureAnnotation Source = null!;
        public string Label = "";
        public SizeF TextSize;
        public PointF DefaultCenter, LabelCenter;
        public float TextAngle;
        public bool Fallback;
        public PointF Anchor, P0, P1;
        public PointF U, N;
        public LinearLayout? Linear;
        public bool HasRays;
        public PointF RayU, RayV;
        public float Sweep, ArcRadius;
        public bool Hovered, Dragging;
    }

    private sealed class AnnotationDrag
    {
        public int Index;
        public PointF StartPointer;
        public Vec2 StartOffset, Offset;
        /// <summary>Newly created dimension follows the pointer without a held button until clicked into place.</summary>
        public bool Placing;
    }

    private const int DRAG_PX = 4;
    private static readonly PickFilter AllPick = new()
    {
        Face = true, Edge = true, Vertex = true, Plane = true,
        DatumPlane = true, DatumAxis = true, DatumPoint = true,
    };
    private static readonly List<SelItem> NoItems = new();

    private ThreeDSession session;
    private Action? selectionOff;
    private readonly Renderer renderer;
    private readonly System.Windows.Forms.Timer loop = new() { Interval = 16 };
    private readonly System.Windows.Forms.Timer rehover = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 150 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<PlaneVis> planes = new();
    private readonly List<CameraState> history = new();
    private System.Windows.Media.Imaging.WriteableBitmap? buffer;
    private int bufW, bufH;
    private bool renderLogDirty, renderLogWatchState;
    private string renderLogKey = "";

    private GestureKind kind = GestureKind.None;
    private double gx, gy, gox, goy;
    private int gbutton;
    /// <summary>The selection box being dragged (view coordinates), null when no box is live.</summary>
    private (double X1, double Y1, double X2, double Y2)? rubber;
    private Vec3 pivot;
    private Point pointer = new(-1, -1);
    private bool pointerIn;
    private long wheelT = -100000;
    private double wheelX = -1000, wheelY = -1000;
    // Wheel notches only move a target; the drawn frames chase it with an exponential approach, so one
    // notch is a short continuous ramp instead of a handful of equal steps. That is what makes a slow
    // spin read as smooth zoom rather than as ticking.
    private double wheelTarget;
    private double wheelShown;
    private long wheelFrameT;
    private const double WheelTauMs = 55;
    // A wheel spin owns the pointer: a hover pick rasterises the model again for each mouse move, so
    // while the spin still owes frames (or barely stopped) the pre-selection waits. 200 ms is longer
    // than the gap between two notches of a slow spin, so hovering never fights the zoom.
    private const int WHEEL_HOVER_QUIET_MS = 200;
    private bool WheelZooming =>
        Math.Abs(wheelTarget - wheelShown) > 2e-4 || Environment.TickCount64 - wheelT < WHEEL_HOVER_QUIET_MS;
    // Camera distance at the last zoom-to-fit: annotation text is sized against it so labels grow and
    // shrink with the part instead of keeping a fixed on-screen size (the user asked for the former).
    private double annoBaseDist = -1;
    // Overlay projections are made with this copy of the camera, set to the published frame's state.
    private readonly Camera overlayCamera = new();
    private double originPx;
    private AnnotationDrag? annotationDrag;
    private int hoverAnnotation = -1;
    private bool swallowMouseUp;
    private VPEvent? pendingEv;
    private double[] selectionColor = { 0.184, 0.486, 0.965 };
    // Set from the paint path, read by the pump's camera callback when it redraws the marker at a new
    // zoom, which is the only reason it is not a local of DrawOrigin.
    private volatile bool originSel;
    private readonly Action repaint;
    private readonly Action cameraWork;

    public bool ShowPlanes;
    public bool ShowOrigin = true;
    public bool ShowPmi = true;
    public bool InvertZoom;
    private PmiModel? pmiSource;
    private PmiModel? pmiWorldModel;
    private Quat pmiRotation = Quat.Identity;
    private Vec3 pmiOffset;
    private double pmiScale = 1;
    private int pmiColorKey;
    private bool pmiValid;
    private bool pmiBatchesApplied;
    private LineBatch? pmiLineBatch;
    private TriBatch? pmiTriBatch;
    private string sectionCapKey = "";
    private SectionCapGroup[]? sectionCapGroups;
    private SectionCapGroup[]? sectionCapApplied;
    private bool modelPartial;
    /// <summary>The point last picked in the view.</summary>
    public Vec3? LastPoint { get; private set; }

    // Workspace hooks (app.pickFilter, extraHighlights, basePlaneVisible).
    public Func<PickFilter>? FilterOf;
    public Func<List<SelItem>?>? ExtraHighlightsOf;
    public Func<bool>? DimOthersOf;
    public Func<BasePlane, bool>? BasePlaneVisibleOf;

    /// <summary>Paints the HUD, triad and start card over the 3D view, in CSS pixels.</summary>
    public Action<UiGraphics, float, float>? PaintOverlay;
    /// <summary>Pointer events over the overlay (CSS pixels); true when the overlay consumed them.</summary>
    public Func<float, float, bool>? OverlayDown;
    public Func<float, float, bool>? OverlayMove;
    public Action<float, float>? OverlayUp;
    public Action? OverlayLeave;

    public Renderer Renderer => renderer;
    public Camera Camera => renderer.Camera;

    /// <summary>A view gesture (orbit, pan, zoom) changed the camera.</summary>
    public event Action? CameraMoved;
    /// <summary>Right click on the view: the item under the cursor (if any), the screen point and the event.</summary>
    public event Action<SelItem?, Point, VPEvent>? ContextRequested;
    /// <summary>Left click on a picked item.</summary>
    public event Action<SelItem?, VPEvent>? Clicked;

    public ThreeDViewport(ThreeDSession session)
    {
        this.session = session;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.Opaque | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = Loc.T("3D view");

        renderer = new Renderer(ThreeDTheme.Build());
        selectionColor = renderer.Theme.Selection;
        renderer.Now = NowMs;
        renderer.Camera.Now = NowMs;
        renderer.OnCamera = OnCameraMoved;
        renderer.OnFrame = FrameDone;
        renderer.RenderRequested = () => { if (!renderer.PumpActive && IsHandleCreated) ArmLoop(); };
        repaint = Invalidate;
        cameraWork = HostCameraWork;
        renderer.SuperSample = 2;
        renderer.FxaaFallback = true;
        // Frames cost 2 to 13 ms and this control's input is what they used to delay: the engine draws
        // on its own thread and this paints the published buffer. BK3D_THREAD=0 puts them back here.
        renderer.StartPump();

        loop.Tick += (_, _) => Tick();
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (kind == GestureKind.None && !renderer.Camera.Animating)
            {
                renderer.SetInteractive(false);
                SetGestureQuality(false);
                LogInteraction();
            }
        };
        rehover.Tick += (_, _) =>
        {
            rehover.Stop();
            if (pointerIn && kind == GestureKind.None && !renderer.Camera.Animating)
            {
                var s = ChromeStyle.Scale(this);
                QueueHover(pointer.X / s, pointer.Y / s);
            }
        };

        selectionOff = session.Selection.On(hoverOnly =>
        {
            RefreshStates(hoverOnly);
            if (!hoverOnly) ContextChanged?.Invoke();
        });
    }

    /// <summary>Points the view at another window's session; the selection subscription follows it.</summary>
    public void SetSession(ThreeDSession next)
    {
        if (ReferenceEquals(session, next)) return;
        this.session = next;
        selectionOff?.Invoke();
        selectionOff = session.Selection.On(hoverOnly =>
        {
            RefreshStates(hoverOnly);
            if (!hoverOnly) ContextChanged?.Invoke();
        });
        LastPoint = null;
        rehover.Stop();
        modelPartial = false;
        sectionCapKey = "";
        sectionCapGroups = null;
        sectionCapApplied = null;
        renderer.SectionCaps = Array.Empty<SectionCapGroup>();
    }

    /// <summary>Notifies the workspace that selection (not only hover) changed.</summary>
    public event Action? ContextChanged;

    private double NowMs() => clock.Elapsed.TotalMilliseconds;

    /// <summary>Runs on this control's thread, from either the paint path or the render pump. Posting
    /// rather than invoking keeps the pump from waiting on the UI thread it is about to wake anyway,
    /// and the catch is the window being torn down while a frame was in flight.</summary>
    private void Post(Action a)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(a);
            else a();
        }
        catch (Exception e) { if (e is not ObjectDisposedException and not InvalidOperationException) throw; }
    }

    /// <summary>The pump finished a frame: repaint from the buffer it published, and write the
    /// render diagnostics once the final model is on screen and again when the GPU state settles.</summary>
    private void FrameDone() => Post(LogRender);

    private void LogRender()
    {
        repaint();
        if (!renderLogDirty && !renderLogWatchState) return;
        var d = renderer.DiagnosticsSnapshot();
        if (d.Partial) return;
        if (d.Triangles <= 0)
        {
            renderLogDirty = false;
            renderLogWatchState = false;
            return;
        }
        renderLogDirty = false;
        var key = d.ModelGeneration + ":" + d.BackendState;
        if (key == renderLogKey) return;
        renderLogKey = key;
        renderLogWatchState = d.BackendState == "pending";
        AppLog.Info(d.ToLogLine());
    }

    private void LogInteraction()
    {
        if (renderer.TakeInteractionDiagnostics() is { } stats) AppLog.Info(stats.ToLogLine());
    }

    private void ArmLoop()
    {
        if (!loop.Enabled) loop.Enabled = true;
    }

    private void BeginInteraction()
    {
        // Once the user moves the camera, a later build result keeps their view instead of refitting.
        session.FitPending = false;
        renderer.SetInteractive(true);
        SetGestureQuality(true);
        RestartSettle(SETTLE_MS);
    }

    /// <summary>
    /// How long after the last input the settled frame restores supersampling. The wheel takes a much
    /// longer one: a wheel spin arrives one notch every 0.1 to 0.2 s, so at the pointer's 150 ms every
    /// notch of a slow spin was followed by a 2x frame of 33 to 54 ms, and the zoom ran at the rhythm
    /// of that frame instead of the notch.
    /// </summary>
    private const int SETTLE_MS = 150;
    private const int SETTLE_WHEEL_MS = 700;

    private void RestartSettle(int ms)
    {
        settle.Stop();
        settle.Interval = ms;
        settle.Start();
    }

    /// <summary>
    /// Frames drawn while the camera moves keep the settled supersampling. Rendering a gesture at one
    /// sample per pixel and restoring 2x only 150 to 700 ms after the last input was exactly what the
    /// user saw as grain: every notch of a slow wheel spin showed a 1x frame between 2x frames. A
    /// gesture whose frames turn out too slow for this GPU steps down through 1.5x to 1x in
    /// <see cref="WatchGestureCost"/>; the settle that ends the gesture brings 2x back.
    /// </summary>
    private void SetGestureQuality(bool moving)
    {
        if (loading) return; // a build holds the view at 1x and restores it itself
        if (renderer.SuperSample >= 1.9999) return;
        renderer.SuperSample = 2;
        Invalidate();
    }

    // A sustained gesture frame slower than this cannot keep up with the display: past it the gesture
    // buys smoothness by giving up supersampling instead of the other way round. Measured on the
    // 1622 × 1061 view of the P40 vGPU, 2x gesture frames sit at 15.4 ms median and 17.9 ms p95, so
    // 24 ms only fires on a GPU that really cannot afford 2x.
    private const double GESTURE_SLOW_MS = 24.0;

    // One slow frame is a spike (a rebuild, a texture upload), not a slow gesture: four in a row are.
    private const int GESTURE_SLOW_FRAMES = 4;
    private int slowGestureFrames;

    /// <summary>
    /// Steps a gesture's supersampling down once four of its frames in a row cost more than the display
    /// can wait for: 2x to 1.5x first, 1.5x to 1x if the slower frames keep coming. Only the gesture is
    /// downgraded, and never back up: 1.5x is the middle the user picked for a large window, and one
    /// direction per gesture keeps the image from flickering between factors while the wheel turns.
    /// </summary>
    private void WatchGestureCost()
    {
        if (loading || !renderer.Interactive)
        {
            slowGestureFrames = 0;
            return;
        }
        if (renderer.SuperSample <= 1.0001) return;
        if (renderer.LastFrameMs <= GESTURE_SLOW_MS)
        {
            slowGestureFrames = 0;
            return;
        }
        if (++slowGestureFrames < GESTURE_SLOW_FRAMES) return;
        slowGestureFrames = 0;
        renderer.SuperSample = renderer.SuperSample > 1.6 ? 1.5 : 1.0;
        Invalidate();
    }

    private void ScheduleSettle()
    {
        if (!renderer.Interactive) return;
        RestartSettle(SETTLE_MS);
    }

    private void Tick()
    {
        if (!IsHandleCreated || IsDisposed) { loop.Enabled = false; return; }
        // The pump ticks the camera and draws; this timer marks a running camera animation as
        // interactive for the gesture diagnostics and asks for the frames.
        if (renderer.Camera.Animating) BeginInteraction();
        PumpWheelZoom();
        WatchGestureCost();
        if (renderer.PumpActive) renderer.RequestRender();
        else renderer.Frame(NowMs());
        if (!renderer.Camera.Animating && !renderer.Dirty && kind == GestureKind.None
            && Math.Abs(wheelTarget - wheelShown) < 2e-4)
            loop.Enabled = false;
    }

    public void ApplyTheme()
    {
        var t = ThreeDTheme.Build();
        selectionColor = t.Selection;
        renderer.Theme = t;
        renderer.RequestRender();
        RefreshOverlays();
    }

    // ---- model and overlay synchronisation ----

    internal bool ShowingCache { get; private set; }

    internal void ShowCache(AssemblyModel.DisplayPreview preview, bool keepView = false)
    {
        ShowingCache = true;
        modelPartial = true;
        sectionCapKey = "";
        sectionCapGroups = null;
        ApplySectionCap(null);
        SetLoading(true);
        var cam = renderer.Camera;
        cam.StopAnimation();
        renderer.SetModel(preview.Mesh, preview.Colors.Length / 4, preview.EdgeCount, isPartial: true);
        renderer.SetFaceColors(preview.Colors);
        cam.SceneRadius = Math.Max(100, ModelRadius() * 2);
        if (!keepView || (session.FitPending && session.Bbox == null))
        {
            var fitState = cam.FitState(ModelCenter(), ModelRadius(), Camera.Views[ViewNames.Trimetric]);
            annoBaseDist = fitState.Distance;
            cam.SetState(fitState);
        }
        if (keepView && cam.Width > 1 && cam.Height > 1) session.FitPending = false;
        renderer.RequestRender();
    }

    /// <summary>Drops the displayed model without touching the pending fit (the document is rebuilding).</summary>
    public void ClearModel()
    {
        if (annotationDrag != null) EndAnnotationDrag(cancelled: true);
        ShowingCache = false;
        modelPartial = false;
        ApplySectionCap(null);
        renderer.SetModel(null, 0, 0);
        renderer.Camera.SceneRadius = 100;
        RefreshStates();
        renderer.RequestRender();
    }

    public void SyncModel() => SyncModel(settleFit: true);

    /// <summary>Frames the pending fit, if any. A tab that was just opened is still empty while its
    /// document loads, so a layout/resize or an early sync can arrive with nothing to frame; the
    /// request has to stay pending then, otherwise the build that finally delivers the model opens
    /// it off screen (e.g. the second STL opened in a session inherited the first model's camera).</summary>
    private void ApplyPendingFit()
    {
        if (!session.FitPending) return;
        if (renderer.Camera.Width <= 1 || renderer.Camera.Height <= 1) return;
        if (session.Bbox == null && renderer.Camera.SceneBounds == null) return;
        session.FitPending = false;
        ZoomToFit(false, false);
    }

    /// <summary>Syncs the model; with settleFit false (a build still in progress) the view fits the parts
    /// finished so far but the pending fit stays pending for the final result.</summary>
    public void SyncModel(bool settleFit, bool isPartial = false)
    {
        ShowingCache = false;
        modelPartial = isPartial;
        ApplySectionCap(SectionCapFor(isPartial));
        renderer.SetModel(session.Mesh, session.Faces.Count, session.Edges.Count, isPartial);
        if (!isPartial)
        {
            renderLogDirty = true;
            renderLogWatchState = false;
        }
        var b = session.Bbox;
        var diag = b != null
            ? Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z))
            : 100;
        renderer.Camera.SceneRadius = Math.Max(diag, 100);
        ApplyModelColor();
        if (session.FitPending && renderer.Camera.Width > 1 && renderer.Camera.Height > 1
            && (session.Bbox != null || renderer.Camera.SceneBounds != null))
        {
            if (settleFit) session.FitPending = false;
            ZoomToFit(false, false);
        }
        RefreshStates();
        renderer.RequestRender();
    }

    public void ApplyModelColor()
    {
        var c = session.Store.Doc.Color;
        renderer.ModelColor = string.IsNullOrEmpty(c) ? null : Bk3D.ThreeD.Platform.Theme.ParseColor(c);
        ApplyFaceColors();
        renderer.RequestRender();
    }

    /// <summary>Feeds each face's colour: the file's own, the Appearance colour of the whole part, or
    /// the Appearance colour of its assembly component or sub-assembly (see FaceColors).</summary>
    private void ApplyFaceColors()
    {
        renderer.SetFaceColors(FaceColors.Resolve(session.Store.Doc, session.Assembly, session.Faces));
    }

    public void RefreshStates(bool hoverOnly = false)
    {
        var faces = new byte[session.Faces.Count];
        var edges = new byte[session.Edges.Count];
        void Mark(SelItem? it, byte bit)
        {
            if (it == null) return;
            if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < faces.Length) faces[it.Index] |= bit;
            if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < edges.Length) edges[it.Index] |= bit;
        }
        foreach (var it in session.Selection.Items) Mark(it, Renderer.STATE_SELECTED);
        Mark(session.Selection.Hover, Renderer.STATE_HOVER);
        foreach (var it in ExtraHighlights()) Mark(it, Renderer.STATE_SELECTED);
        if (DimOthersOf?.Invoke() == true)
        {
            for (var i = 0; i < faces.Length; i++)
                if ((faces[i] & Renderer.STATE_SELECTED) == 0) faces[i] |= Renderer.STATE_DIMMED;
            for (var i = 0; i < edges.Length; i++)
                if ((edges[i] & Renderer.STATE_SELECTED) == 0) edges[i] |= Renderer.STATE_DIMMED;
        }
        renderer.SetStates(faces, edges);
        DrawVertices();
        DrawReferenceGeometry(hoverOnly);
    }

    /// <summary>Moves the clipping planes without rebuilding exact section geometry; the drag ends through RefreshStates.</summary>
    internal void PreviewSections(IReadOnlyList<SectionPlane> planes)
    {
        sectionCapKey = "";
        sectionCapGroups = null;
        ApplySectionCap(null);
        // No exact caps exist for these positions, and the fallback re-rasterises the whole body
        // every frame: hide the cut faces for the length of the drag instead of stalling it.
        renderer.SectionCapHidden = true;
        renderer.SetSections(planes);
        renderer.RequestRender();
    }

    internal void PreviewSection(SectionPlane plane) => PreviewSections(new[] { plane });

    private List<SelItem> ExtraHighlights() => ExtraHighlightsOf?.Invoke() ?? NoItems;

    // Selection boxes list faces and edges by object reference; the view keeps
    // them apart the way the reference does, by their full serialized content.
    private static bool SameItemJson(SelItem? a, SelItem? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return JsonSerializer.Serialize(a, ThreeDJson.Options) == JsonSerializer.Serialize(b, ThreeDJson.Options);
    }

    private static bool SameRef(PlaneRef? a, PlaneRef? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return JsonSerializer.Serialize(a, ThreeDJson.Options) == JsonSerializer.Serialize(b, ThreeDJson.Options);
    }

    public void RehoverSoon()
    {
        if (!pointerIn) return;
        rehover.Stop();
        rehover.Start();
    }

    public void RefreshOverlays()
    {
        if (annotationDrag == null)
        {
            hoverAnnotation = -1;
            if (Cursor == Cursors.SizeAll) Cursor = Cursors.Default;
        }
        DrawReferenceGeometry(false);
        Invalidate();
    }

    /// <summary>
    /// A rebuild takes seconds, and an idle frame at full supersampling costs the
    /// UI thread a quarter of its time repainting the body that is about to be
    /// replaced, on the same cores the kernel is meshing on.
    /// </summary>
    public void SetLoading(bool loading)
    {
        if (IsDisposed) return;
        this.loading = loading;
        var ss = loading ? 1 : 2;
        if (renderer.SuperSample == ss) return;
        renderer.SuperSample = ss;
        Invalidate();
    }

    /// <summary>True while a build has the view at 1x, so a gesture does not fight it for the factor.</summary>
    private bool loading;

    /// <summary>Section highlights, planes and origin.</summary>
    private void DrawReferenceGeometry(bool hoverOnly)
    {
        SyncSectionCap();
        DrawSectionOverlay();
        DrawPlanes();
        DrawDatums();
        originSel = session.Selection.Has(SelItem.Origin()) || session.Selection.Hover?.Kind == SelKinds.Origin;
        DrawOrigin();
        DrawPmi();
        renderer.RequestRender();
    }

    private static double SectionEps(SectionPlane p) => 1e-6 * (1 + Math.Abs(p.Offset));

    private static bool OutsideOtherSections(IReadOnlyList<SectionPlane> sections, int ownIndex, Vec3 p)
    {
        for (var i = 0; i < sections.Count; i++)
        {
            if (i == ownIndex) continue;
            var q = sections[i];
            if (Vec.Dot(q.Normal, p) - q.Offset > SectionEps(q)) return true;
        }
        return false;
    }

    private static List<Vec3> ClipTriangleToSections(float[] tris, int offset, IReadOnlyList<SectionPlane> sections, int ownIndex)
    {
        var poly = new List<Vec3>(4)
        {
            new(tris[offset], tris[offset + 1], tris[offset + 2]),
            new(tris[offset + 3], tris[offset + 4], tris[offset + 5]),
            new(tris[offset + 6], tris[offset + 7], tris[offset + 8]),
        };
        for (var qi = 0; qi < sections.Count && poly.Count >= 3; qi++)
        {
            if (qi == ownIndex) continue;
            var q = sections[qi];
            var eps = SectionEps(q);
            var next = new List<Vec3>(poly.Count + 1);
            for (var j = 0; j < poly.Count; j++)
            {
                var a = poly[j];
                var b = poly[(j + 1) % poly.Count];
                var da = Vec.Dot(q.Normal, a) - q.Offset - eps;
                var db = Vec.Dot(q.Normal, b) - q.Offset - eps;
                var ina = da <= 0;
                var inb = db <= 0;
                if (ina != inb)
                {
                    var t = Math.Clamp(da / (da - db), 0, 1);
                    next.Add(Vec.Lerp(a, b, t));
                }
                if (inb) next.Add(b);
            }
            poly = next;
        }
        return poly;
    }

    private static bool ClipSegmentToOtherSections(IReadOnlyList<SectionPlane> sections, int ownIndex, ref Vec3 a, ref Vec3 b)
    {
        for (var qi = 0; qi < sections.Count; qi++)
        {
            if (qi == ownIndex) continue;
            var q = sections[qi];
            var eps = SectionEps(q);
            var da = Vec.Dot(q.Normal, a) - q.Offset - eps;
            var db = Vec.Dot(q.Normal, b) - q.Offset - eps;
            var ina = da <= 0;
            var inb = db <= 0;
            if (!ina && !inb) return false;
            if (ina && inb) continue;
            var den = da - db;
            if (Math.Abs(den) < 1e-15) return false;
            var t = Math.Clamp(da / den, 0, 1);
            var hit = Vec.Lerp(a, b, t);
            if (!ina) a = hit;
            else b = hit;
        }
        return true;
    }

    private sealed class SectionOverlayState
    {
        public int Index;
        public SectionPlane Plane = null!;
        public SectionModel Model = null!;
        public string Token = "";
        public readonly HashSet<int> SelFaces = new();
        public readonly HashSet<int> SelEdges = new();
        public int HoverFace = -1;
        public int HoverEdge = -1;
    }

    private sealed class SectionPickEntry
    {
        public int Index;
        public SectionModel Model = null!;
        public string Token = "";
    }

    /// <summary>Builds the exact cut-face triangles of the active sections, grouped by plane so each draws in its own colour.</summary>
    private SectionCapGroup[]? SectionCapFor(bool partial)
    {
        var sections = renderer.Sections;
        if (sections.Count == 0 || partial || ShowingCache || session.Mesh == null)
        {
            sectionCapKey = "";
            sectionCapGroups = null;
            return null;
        }
        var tokens = new string[sections.Count];
        for (var i = 0; i < sections.Count; i++)
        {
            tokens[i] = session.SectionTokenNow(sections[i]);
            if (tokens[i].Length == 0)
            {
                sectionCapKey = "";
                sectionCapGroups = null;
                return null;
            }
        }
        var key = string.Join("|", tokens);
        if (sectionCapKey == key && sectionCapGroups != null) return sectionCapGroups;
        sectionCapKey = "";
        sectionCapGroups = null;
        var groups = new List<SectionCapGroup>(sections.Count);
        for (var i = 0; i < sections.Count; i++)
        {
            var model = session.SectionFor(sections[i]);
            if (model == null || model.Faces.Count == 0) continue;
            var tris = new List<float>();
            foreach (var face in model.Faces)
            {
                var t = face.Triangles;
                if (t.Length < 9 || t.Length % 9 != 0)
                {
                    sectionCapKey = "";
                    sectionCapGroups = null;
                    return null;
                }
                if (sections.Count == 1)
                {
                    for (var k = 0; k < t.Length; k++) tris.Add(t[k]);
                    continue;
                }
                for (var k = 0; k + 8 < t.Length; k += 9)
                {
                    var poly = ClipTriangleToSections(t, k, sections, i);
                    for (var p = 1; p + 1 < poly.Count; p++)
                    {
                        var a = poly[0]; var b = poly[p]; var c = poly[p + 1];
                        tris.Add((float)a.X); tris.Add((float)a.Y); tris.Add((float)a.Z);
                        tris.Add((float)b.X); tris.Add((float)b.Y); tris.Add((float)b.Z);
                        tris.Add((float)c.X); tris.Add((float)c.Y); tris.Add((float)c.Z);
                    }
                }
            }
            if (tris.Count >= 9)
                groups.Add(new SectionCapGroup(sections[i], tris.ToArray()));
        }
        if (groups.Count == 0) return null;
        var result = groups.ToArray();
        sectionCapKey = key;
        sectionCapGroups = result;
        return result;
    }

    private void SyncSectionCap()
    {
        // The drag is over: the exact cut faces are rebuilt below, so stop hiding them.
        renderer.SectionCapHidden = false;
        ApplySectionCap(SectionCapFor(modelPartial));
    }

    private void ApplySectionCap(SectionCapGroup[]? groups)
    {
        if (ReferenceEquals(sectionCapApplied, groups)) return;
        sectionCapApplied = groups;
        renderer.SectionCaps = groups ?? Array.Empty<SectionCapGroup>();
    }

    private void DrawSectionOverlay()
    {
        var theme = renderer.Theme;
        List<(SelItem Item, bool Hover)>? wanted = null;
        void Consider(SelItem? it, bool hover)
        {
            if (it == null || !SelItem.IsSectionKind(it.Kind)) return;
            (wanted ??= new()).Add((it, hover));
        }
        foreach (var it in session.Selection.Items) Consider(it, false);
        Consider(session.Selection.Hover, true);
        foreach (var it in ExtraHighlights()) Consider(it, false);
        void Clear()
        {
            renderer.SetTris("sectionFill", null);
            renderer.SetLines("sectionEdges", null);
        }
        var sections = renderer.Sections;
        if (wanted == null || sections.Count == 0) { Clear(); return; }
        var states = new List<SectionOverlayState>();
        for (var i = 0; i < sections.Count; i++)
        {
            var model = session.SectionFor(sections[i]);
            if (model == null || !model.HasGeometry) continue;
            var token = session.SectionToken(model);
            if (token.Length == 0) continue;
            states.Add(new SectionOverlayState { Index = i, Plane = sections[i], Model = model, Token = token });
        }
        if (states.Count == 0) { Clear(); return; }
        foreach (var (it, hover) in wanted)
        {
            var state = states.FirstOrDefault(s => s.Token == it.SectionKey);
            if (state == null) continue;
            if (it.Kind == SelKinds.SectionFace)
            {
                if (hover) { if (state.HoverFace < 0) state.HoverFace = it.Index; }
                else state.SelFaces.Add(it.Index);
            }
            else if (it.Kind == SelKinds.SectionEdge)
            {
                if (hover) { if (state.HoverEdge < 0) state.HoverEdge = it.Index; }
                else state.SelEdges.Add(it.Index);
            }
        }
        if (states.All(s => s.SelFaces.Count == 0 && s.SelEdges.Count == 0 && s.HoverFace < 0 && s.HoverEdge < 0))
        {
            Clear();
            return;
        }
        var multi = sections.Count > 1;
        var triPos = new List<float>();
        var triCol = new List<byte>();
        void AppendFlat(List<Vec3> poly, byte r, byte g, byte b, byte alpha)
        {
            for (var i = 1; i + 1 < poly.Count; i++)
            {
                var a = poly[0]; var bb = poly[i]; var c = poly[i + 1];
                triPos.Add((float)a.X); triPos.Add((float)a.Y); triPos.Add((float)a.Z);
                triPos.Add((float)bb.X); triPos.Add((float)bb.Y); triPos.Add((float)bb.Z);
                triPos.Add((float)c.X); triPos.Add((float)c.Y); triPos.Add((float)c.Z);
                for (var k = 0; k < 3; k++)
                {
                    triCol.Add(r); triCol.Add(g); triCol.Add(b); triCol.Add(alpha);
                }
            }
        }
        void AddFill(SectionOverlayState state, int idx, double[] c, byte alpha)
        {
            if (idx < 0 || idx >= state.Model.Faces.Count) return;
            var tris = state.Model.Faces[idx].Triangles;
            if (tris.Length == 0) return;
            var r = (byte)Math.Round(c[0] * 255);
            var g = (byte)Math.Round(c[1] * 255);
            var b = (byte)Math.Round(c[2] * 255);
            if (!multi)
            {
                for (var i = 0; i + 2 < tris.Length; i += 3)
                {
                    triPos.Add(tris[i]); triPos.Add(tris[i + 1]); triPos.Add(tris[i + 2]);
                    triCol.Add(r); triCol.Add(g); triCol.Add(b); triCol.Add(alpha);
                }
                return;
            }
            for (var i = 0; i + 8 < tris.Length; i += 9)
                AppendFlat(ClipTriangleToSections(tris, i, sections, state.Index), r, g, b, alpha);
        }
        foreach (var state in states)
        {
            foreach (var idx in state.SelFaces) AddFill(state, idx, selectionColor, 64);
            if (state.HoverFace >= 0 && !state.SelFaces.Contains(state.HoverFace))
                AddFill(state, state.HoverFace, theme.Hover, 90);
        }
        renderer.SetTris("sectionFill", triPos.Count > 0
            ? new TriBatch { Positions = triPos.ToArray(), Colors = triCol.ToArray(), Depth = "test", Order = 1 }
            : null);

        var linePos = new List<float>();
        var lineCol = new List<byte>();
        void AddEdge(SectionOverlayState state, int idx, double[] c)
        {
            if (idx < 0 || idx >= state.Model.Edges.Count) return;
            var e = state.Model.Edges[idx];
            var r = (byte)Math.Round(c[0] * 255);
            var g = (byte)Math.Round(c[1] * 255);
            var b = (byte)Math.Round(c[2] * 255);
            void Seg(Vec3 a, Vec3 bb)
            {
                if (multi && !ClipSegmentToOtherSections(sections, state.Index, ref a, ref bb)) return;
                linePos.Add((float)a.X); linePos.Add((float)a.Y); linePos.Add((float)a.Z);
                linePos.Add((float)bb.X); linePos.Add((float)bb.Y); linePos.Add((float)bb.Z);
                lineCol.Add(r); lineCol.Add(g); lineCol.Add(b); lineCol.Add(255);
                lineCol.Add(r); lineCol.Add(g); lineCol.Add(b); lineCol.Add(255);
            }
            foreach (var poly in e.Polylines)
            {
                for (var i = 0; i + 1 < poly.Length; i++) Seg(poly[i], poly[i + 1]);
                if (e.Closed && e.Polylines.Count == 1 && poly.Length > 2) Seg(poly[^1], poly[0]);
            }
        }
        foreach (var state in states)
        {
            foreach (var idx in state.SelEdges) AddEdge(state, idx, selectionColor);
            if (state.HoverEdge >= 0 && !state.SelEdges.Contains(state.HoverEdge))
                AddEdge(state, state.HoverEdge, theme.Hover);
        }
        renderer.SetLines("sectionEdges", linePos.Count > 0
            ? new LineBatch
            {
                Positions = linePos.ToArray(), Colors = lineCol.ToArray(), Width = 2.0, Depth = "test", Order = 8,
                Clip = false, Bias = 1e-4,
            }
            : null);
    }

    private void DrawPmi()
    {
        var source = ShowPmi ? session.Pmi : null;
        if (source == null || source.IsEmpty)
        {
            pmiSource = null;
            pmiWorldModel = null;
            pmiValid = false;
            pmiLineBatch = null;
            pmiTriBatch = null;
            if (pmiBatchesApplied)
            {
                renderer.SetLines("pmi", null);
                renderer.SetTris("pmi", null);
                pmiBatchesApplied = false;
            }
            return;
        }
        var import = session.PmiImport();
        var rotation = import?.Rotation is { } q ? Vec.QNormalize(q) : Quat.Identity;
        var offset = import?.Offset ?? Vec3.Zero;
        var scale = PartTransform.ScaleOf(import);
        var warning = ThreeDTheme.Color("--warning");
        var colorKey = (warning.ToArgb() & 0x00FFFFFF) | unchecked((int)0xFF000000);
        var same = pmiValid && ReferenceEquals(pmiSource, source)
            && pmiRotation == rotation && pmiOffset == offset && pmiScale == scale && pmiColorKey == colorKey;
        if (!same)
        {
            pmiSource = source;
            pmiRotation = rotation;
            pmiOffset = offset;
            pmiScale = scale;
            pmiColorKey = colorKey;
            pmiValid = true;
            pmiWorldModel = source.Transformed(rotation, offset, scale);
            var lineColors = new byte[pmiWorldModel.Lines.Length / 6 * 4];
            var triColors = new byte[pmiWorldModel.Tris.Length / 3 * 4];
            var lr = warning.R;
            var lg = warning.G;
            var lb = warning.B;
            for (var i = 0; i < lineColors.Length; i += 4)
            {
                lineColors[i] = lr;
                lineColors[i + 1] = lg;
                lineColors[i + 2] = lb;
                lineColors[i + 3] = 255;
            }
            for (var i = 0; i < triColors.Length; i += 4)
            {
                triColors[i] = lr;
                triColors[i + 1] = lg;
                triColors[i + 2] = lb;
                triColors[i + 3] = 190;
            }
            pmiLineBatch = pmiWorldModel.Lines.Length > 0
                ? new LineBatch
                {
                    Positions = pmiWorldModel.Lines, Colors = lineColors, Width = 1.6, Depth = "test",
                    Order = 1, Clip = false, Bias = 1e-4,
                }
                : null;
            pmiTriBatch = pmiWorldModel.Tris.Length > 0
                ? new TriBatch { Positions = pmiWorldModel.Tris, Colors = triColors, Depth = "test", Order = 1 }
                : null;
            pmiBatchesApplied = false;
        }
        if (!pmiBatchesApplied)
        {
            renderer.SetLines("pmi", pmiLineBatch);
            renderer.SetTris("pmi", pmiTriBatch);
            pmiBatchesApplied = true;
        }
    }

    /// <summary>
    /// Annotation scale derived from the camera: 1 at the fit zoom, then proportional to how far the
    /// view is zoomed in or out, clamped so a detail zoom does not turn the labels into billboards
    /// and a far zoom keeps them readable.
    /// </summary>
    /// <summary>
    /// Camera for the overlays laid over the bitmap: the one the published frame was drawn with. The
    /// pump runs one frame ahead of the host, so projecting labels with the live camera made them swim
    /// against the part while zooming (the user's "the dimension lags half a beat").
    /// </summary>
    private Camera OverlayCam()
    {
        var live = renderer.Camera;
        overlayCamera.Width = live.Width;
        overlayCamera.Height = live.Height;
        overlayCamera.Fov = live.Fov;
        overlayCamera.SceneRadius = live.SceneRadius;
        overlayCamera.SceneBounds = live.SceneBounds;
        overlayCamera.SetState(renderer.PublishedCamera ?? live.State());
        return overlayCamera;
    }

    private float AnnoScale()
    {
        var cam = OverlayCam();
        var baseDist = annoBaseDist > 0 ? annoBaseDist : cam.Distance;
        var ratio = baseDist / Math.Max(1e-9, cam.Distance);
        if (!double.IsFinite(ratio)) return 1f;
        return (float)Math.Clamp(ratio, 0.65, 2.6);
    }

    private void PaintPmiLabels(UiGraphics g, float width, float height)
    {
        var model = ShowPmi ? pmiWorldModel : null;
        if (model == null || model.Texts.Count == 0) return;
        var camera = OverlayCam();
        var vp = camera.ViewProj();
        var scale = AnnoScale();
        var font = ChromeStyle.Ui(14f * scale);
        var fg = ThreeDTheme.Color("--warning");
        var bg = ThreeDTheme.Color("--panel", 225);
        var border = ThreeDTheme.Color("--border-strong", 210);
        var padX = 4f * scale;
        var padY = 2f * scale;
        foreach (var text in model.Texts)
        {
            if (string.IsNullOrWhiteSpace(text.Text)) continue;
            var p = text.Position;
            var clipW = vp[3] * p.X + vp[7] * p.Y + vp[11] * p.Z + vp[15];
            if (clipW <= 1e-6) continue;
            var (sx, sy, depth) = camera.Project(p, vp);
            if (!double.IsFinite(sx) || !double.IsFinite(sy) || depth < -1 || depth > 1) continue;
            if (sx < -200 || sx > width + 200 || sy < -80 || sy > height + 80) continue;
            var label = text.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (label.Length == 0) continue;
            var ft = WpfText.Make(label, font, fg, g.PixelsPerDip, false, false, 0);
            var boxW = (float)ft.WidthIncludingTrailingWhitespace + padX * 2;
            var boxH = (float)ft.Height + padY * 2;
            var x = text.Align switch
            {
                "center" => (float)sx - boxW / 2,
                "right" => (float)sx - boxW,
                _ => (float)sx,
            };
            var y = (float)sy - boxH / 2;
            if (x > width || y > height || x + boxW < 0 || y + boxH < 0) continue;
            var rect = new RectangleF(x, y, boxW, boxH);
            ChromeStyle.Box(g, rect, 3f, bg, border, 1f);
            g.DrawText(ft, x + padX, y + padY);
        }
    }

    private void PaintMeasureAnnotations(UiGraphics g, float width, float height)
    {
        var doc = session.Store.Doc;
        var camera = OverlayCam();
        var color = ThreeDTheme.Color("--selection");
        var scale = AnnoScale();
        var font = ChromeStyle.Ui(14f * scale);
        if (doc.EnvelopeBox && session.Bbox is { } box)
            PaintEnvelope(g, box, camera, width, height, doc, font, color);
        var layouts = BuildAnnotationLayouts(width, height, g.PixelsPerDip, scale);
        foreach (var layout in layouts)
        {
            if (layout.LabelCenter.X < -400 || layout.LabelCenter.X > width + 400
                || layout.LabelCenter.Y < -200 || layout.LabelCenter.Y > height + 200) continue;
            var ft = WpfText.Make(layout.Label, font, color, g.PixelsPerDip, false, false, 0);
            var highlight = layout.Hovered || layout.Dragging;
            switch (layout.Source.Kind)
            {
                case MeasureAnnotationKind.Angle when layout.HasRays:
                    PaintAngleDimension(g, layout, ft, color, highlight);
                    break;
                case MeasureAnnotationKind.Radius when !layout.Fallback:
                    PaintRadiusDimension(g, layout, ft, color, highlight);
                    break;
                case MeasureAnnotationKind.Diameter when !layout.Fallback:
                    PaintDiameterDimension(g, layout, ft, color, highlight);
                    break;
                case MeasureAnnotationKind.Distance when layout.Linear != null:
                    PaintLinearDimension(g, layout.Linear, ft, layout.TextSize, layout.LabelCenter, color, highlight);
                    break;
                default:
                    PaintFallbackCallout(g, layout, ft, color, highlight);
                    break;
            }
        }
    }

    private List<AnnotationLayout> BuildAnnotationLayouts(float width, float height, double pixelsPerDip, float scale)
    {
        var list = new List<AnnotationLayout>();
        var doc = session.Store.Doc;
        var annotations = doc.MeasureAnnotations;
        if (annotations is not { Count: > 0 }) return list;
        var camera = OverlayCam();
        var vp = camera.ViewProj();
        bool Project(Vec3 p, out PointF q)
        {
            q = default;
            var clipW = vp[3] * p.X + vp[7] * p.Y + vp[11] * p.Z + vp[15];
            if (clipW <= 1e-6) return false;
            var (px, py, depth) = camera.Project(p, vp);
            if (!double.IsFinite(px) || !double.IsFinite(py) || depth < -1 || depth > 1) return false;
            q = new PointF((float)px, (float)py);
            return true;
        }
        var refCenter = new PointF(width / 2f, height / 2f);
        if (session.Bbox is { } bbox)
        {
            var boxCenter = new Vec3(
                (bbox.Min.X + bbox.Max.X) / 2,
                (bbox.Min.Y + bbox.Max.Y) / 2,
                (bbox.Min.Z + bbox.Max.Z) / 2);
            if (Project(boxCenter, out var projected)) refCenter = projected;
        }
        var font = ChromeStyle.Ui(14f * scale);
        SizeF SizeOf(string text)
        {
            var ft = WpfText.Make(text, font, Color.Black, pixelsPerDip, false, false, 0);
            return new SizeF((float)ft.WidthIncludingTrailingWhitespace, (float)ft.Height);
        }
        for (var i = 0; i < annotations.Count; i++)
        {
            var annotation = annotations[i];
            if (annotation is null || !annotation.IsValid) continue;
            var label = MeasureAnnotation.FormatLabel(annotation, doc);
            if (string.IsNullOrWhiteSpace(label)) continue;
            var ts = SizeOf(label);
            var offset = annotationDrag != null && annotationDrag.Index == i
                ? annotationDrag.Offset
                : annotation.LabelOffset ?? Vec2.Zero;
            var hovered = hoverAnnotation == i;
            var dragging = annotationDrag?.Index == i;
            var ox = (float)offset.X;
            var oy = (float)offset.Y;
            if (annotation.Kind == MeasureAnnotationKind.Distance)
            {
                if (!Project(annotation.A, out var a) || !Project(annotation.B, out var b)) continue;
                var mid = Mid(a, b);
                if (!BuildLinear(a, b, ts, offset, refCenter, 28f * scale, out var linear, out var defaultCenter, out var labelCenter)
                    || linear is null)
                {
                    list.Add(MakeFallbackLayout(i, annotation, label, ts, mid, offset, hovered, dragging));
                    continue;
                }
                list.Add(new AnnotationLayout
                {
                    Index = i, Source = annotation, Label = label, TextSize = ts,
                    DefaultCenter = defaultCenter, LabelCenter = labelCenter, TextAngle = linear.TextAngle,
                    Anchor = mid, P0 = a, P1 = b, U = linear.U, N = linear.N,
                    Linear = linear, Hovered = hovered, Dragging = dragging,
                });
                continue;
            }
            if (annotation.Kind == MeasureAnnotationKind.Radius)
            {
                if (!Project(annotation.A, out var center) || !Project(annotation.B, out var rim)) continue;
                var dx = rim.X - center.X;
                var dy = rim.Y - center.Y;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                if (!float.IsFinite(len) || len < 3f)
                {
                    list.Add(MakeFallbackLayout(i, annotation, label, ts, center, offset, hovered, dragging));
                    continue;
                }
                var dir = new PointF(dx / len, dy / len);
                var extent = MathF.Abs(dir.X) * ts.Width / 2f + MathF.Abs(dir.Y) * ts.Height / 2f;
                var defaultCenter = new PointF(rim.X + dir.X * (extent + 6f), rim.Y + dir.Y * (extent + 6f));
                var labelCenter = new PointF(defaultCenter.X + ox, defaultCenter.Y + oy);
                list.Add(new AnnotationLayout
                {
                    Index = i, Source = annotation, Label = label, TextSize = ts,
                    DefaultCenter = defaultCenter, LabelCenter = labelCenter, TextAngle = 0f,
                    Anchor = rim, P0 = center, P1 = rim, Hovered = hovered, Dragging = dragging,
                });
                continue;
            }
            if (annotation.Kind == MeasureAnnotationKind.Diameter)
            {
                if (!Project(annotation.A, out var a) || !Project(annotation.B, out var b)) continue;
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                var mid = Mid(a, b);
                if (!float.IsFinite(len) || len < 6f)
                {
                    list.Add(MakeFallbackLayout(i, annotation, label, ts, mid, offset, hovered, dragging));
                    continue;
                }
                var u = new PointF(dx / len, dy / len);
                var n = AwayNormal(u, mid, refCenter);
                var outX = mid.X - refCenter.X;
                var outY = mid.Y - refCenter.Y;
                var outLen = MathF.Sqrt(outX * outX + outY * outY);
                var radial = outLen > 2f ? new PointF(outX / outLen, outY / outLen) : n;
                var extent = MathF.Abs(radial.X) * ts.Width / 2f + MathF.Abs(radial.Y) * ts.Height / 2f;
                var reach = len / 2f + extent + 6f;
                var defaultCenter = new PointF(mid.X + radial.X * reach, mid.Y + radial.Y * reach);
                var labelCenter = new PointF(defaultCenter.X + ox, defaultCenter.Y + oy);
                list.Add(new AnnotationLayout
                {
                    Index = i, Source = annotation, Label = label, TextSize = ts,
                    DefaultCenter = defaultCenter, LabelCenter = labelCenter, TextAngle = 0f,
                    Anchor = mid, P0 = a, P1 = b, U = u, N = n, Hovered = hovered, Dragging = dragging,
                });
                continue;
            }
            if (!Project(annotation.A, out var anchor)) continue;
            var rayA = default(Vec3);
            var rayB = default(Vec3);
            var rayU = default(PointF);
            var rayV = default(PointF);
            var hasRays = false;
            if (annotation.RayA is Vec3 ra && annotation.RayB is Vec3 rb
                && TryScreenDir(ra, camera, out var ru) && TryScreenDir(rb, camera, out var rv)
                && Vec.Len(Vec.Cross(ra, rb)) > 1e-6)
            {
                rayA = ra;
                rayB = rb;
                rayU = ru;
                rayV = rv;
                hasRays = true;
            }
            if (hasRays)
            {
                var cross = Vec.Cross(rayA, rayB);
                var orient = Vec.Dot(cross, camera.Back) >= 0 ? -1f : 1f;
                var dot = Math.Clamp(rayU.X * rayV.X + rayU.Y * rayV.Y, -1f, 1f);
                var mag = MathF.Acos(dot);
                if (mag >= 1e-3f)
                {
                    var sweep = orient * mag;
                    var a0 = MathF.Atan2(rayU.Y, rayU.X);
                    var midAngle = a0 + sweep / 2f;
                    var bis = new PointF(MathF.Cos(midAngle), MathF.Sin(midAngle));
                    var r0 = 42f * scale;
                    var gap = 8f * scale;
                    var extent0 = MathF.Abs(bis.X) * ts.Width / 2f + MathF.Abs(bis.Y) * ts.Height / 2f;
                    var reach = r0 + gap + extent0;
                    var defaultCenter = new PointF(anchor.X + bis.X * reach, anchor.Y + bis.Y * reach);
                    var labelCenter = new PointF(defaultCenter.X + ox, defaultCenter.Y + oy);
                    var rdx = labelCenter.X - anchor.X;
                    var rdy = labelCenter.Y - anchor.Y;
                    var rdLen = MathF.Sqrt(rdx * rdx + rdy * rdy);
                    var rdir = rdLen > 1e-3f ? new PointF(rdx / rdLen, rdy / rdLen) : bis;
                    var extent = MathF.Abs(rdir.X) * ts.Width / 2f + MathF.Abs(rdir.Y) * ts.Height / 2f;
                    var arcRadius = Math.Clamp(rdLen - gap - extent, 16f, 600f);
                    list.Add(new AnnotationLayout
                    {
                        Index = i, Source = annotation, Label = label, TextSize = ts,
                        DefaultCenter = defaultCenter, LabelCenter = labelCenter, TextAngle = 0f,
                        Anchor = anchor, P0 = anchor, P1 = anchor, HasRays = true,
                        RayU = rayU, RayV = rayV, Sweep = sweep, ArcRadius = arcRadius,
                        Hovered = hovered, Dragging = dragging,
                    });
                    continue;
                }
            }
            list.Add(MakeFallbackLayout(i, annotation, label, ts, anchor, offset, hovered, dragging));
        }
        return list;
    }

    private static AnnotationLayout MakeFallbackLayout(int index, MeasureAnnotation source, string label, SizeF ts,
        PointF anchor, Vec2 offset, bool hovered, bool dragging)
    {
        var defaultCenter = new PointF(anchor.X + ts.Width / 2f + 14f, anchor.Y - ts.Height / 2f - 14f);
        return new AnnotationLayout
        {
            Index = index, Source = source, Label = label, TextSize = ts,
            DefaultCenter = defaultCenter,
            LabelCenter = new PointF(defaultCenter.X + (float)offset.X, defaultCenter.Y + (float)offset.Y),
            TextAngle = 0f, Fallback = true, Anchor = anchor, P0 = anchor, P1 = anchor,
            Hovered = hovered, Dragging = dragging,
        };
    }

    private static bool BuildLinear(PointF a, PointF b, SizeF ts, Vec2 offset, PointF refCenter, float defaultOffset,
        out LinearLayout? linear, out PointF defaultCenter, out PointF labelCenter)
    {
        linear = null;
        defaultCenter = a;
        labelCenter = a;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (!float.IsFinite(len) || len < 6f) return false;
        var u = new PointF(dx / len, dy / len);
        var mid = Mid(a, b);
        var n = AwayNormal(u, mid, refCenter);
        var ox = (float)offset.X;
        var oy = (float)offset.Y;
        var along = ox * u.X + oy * u.Y;
        var perp = ox * n.X + oy * n.Y;
        var d = defaultOffset + perp;
        if (MathF.Abs(d) < 12f) d = d < 0 ? -12f : 12f;
        var angle = UprightAngle(u);
        defaultCenter = new PointF(mid.X + n.X * defaultOffset, mid.Y + n.Y * defaultOffset);
        labelCenter = new PointF(mid.X + u.X * along + n.X * d, mid.Y + u.Y * along + n.Y * d);
        linear = new LinearLayout { A = a, B = b, U = u, N = n, D = d, Along = along, Length = len, TextAngle = angle };
        return true;
    }

    private static PointF Mid(PointF a, PointF b) => new((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);

    private static PointF AwayNormal(PointF u, PointF mid, PointF refCenter)
    {
        var n = new PointF(-u.Y, u.X);
        var tx = mid.X - refCenter.X;
        var ty = mid.Y - refCenter.Y;
        var away = n.X * tx + n.Y * ty;
        if (MathF.Abs(away) > 0.5f)
        {
            if (away < 0) n = new PointF(-n.X, -n.Y);
        }
        else if (n.Y > 0.001f || (MathF.Abs(n.Y) <= 0.001f && n.X < 0))
        {
            n = new PointF(-n.X, -n.Y);
        }
        return n;
    }

    private static float UprightAngle(PointF u)
    {
        var angle = MathF.Atan2(u.Y, u.X);
        if (angle > MathF.PI / 2f) angle -= MathF.PI;
        else if (angle <= -MathF.PI / 2f) angle += MathF.PI;
        if (MathF.Abs(angle - MathF.PI / 2f) < 1e-4f) angle = -MathF.PI / 2f;
        return angle;
    }

    private static bool TryScreenDir(Vec3 v, Camera camera, out PointF dir)
    {
        dir = default;
        var len = Vec.Len(v);
        if (!double.IsFinite(len) || len < 1e-9) return false;
        var n = v * (1.0 / len);
        var x = Vec.Dot(n, camera.Right);
        var y = -Vec.Dot(n, camera.Up);
        var screenLen = Math.Sqrt(x * x + y * y);
        if (!double.IsFinite(screenLen) || screenLen < 0.08) return false;
        dir = new PointF((float)(x / screenLen), (float)(y / screenLen));
        return true;
    }

    private static void PaintLinearDimension(UiGraphics g, LinearLayout l, FormattedText ft, SizeF ts,
        PointF labelCenter, Color color, bool highlight)
    {
        using var pen = new Pen(color, highlight ? 1.8f : 1.35f);
        var a = l.A;
        var b = l.B;
        var u = l.U;
        var n = l.N;
        var d = l.D;
        var a1 = new PointF(a.X + n.X * d, a.Y + n.Y * d);
        var b1 = new PointF(b.X + n.X * d, b.Y + n.Y * d);
        var side = d >= 0 ? 1f : -1f;
        const float gap = 3f;
        const float over = 4f;
        g.DrawLine(pen, a.X + n.X * gap * side, a.Y + n.Y * gap * side,
            a1.X + n.X * over * side, a1.Y + n.Y * over * side);
        g.DrawLine(pen, b.X + n.X * gap * side, b.Y + n.Y * gap * side,
            b1.X + n.X * over * side, b1.Y + n.Y * over * side);
        var len = l.Length;
        var half = len / 2f;
        var mid1 = Mid(a1, b1);
        PointF At(float s) => new(mid1.X + u.X * s, mid1.Y + u.Y * s);
        const float textGap = 4f;
        var labelStart = l.Along - ts.Width / 2f - textGap;
        var labelEnd = l.Along + ts.Width / 2f + textGap;
        if (labelStart >= half)
        {
            g.DrawLine(pen, At(-half), At(labelStart));
        }
        else if (labelEnd <= -half)
        {
            g.DrawLine(pen, At(labelEnd), At(half));
        }
        else
        {
            var g0 = Math.Max(-half, labelStart);
            var g1 = Math.Min(half, labelEnd);
            if (g0 > -half + 0.5f) g.DrawLine(pen, At(-half), At(g0));
            if (g1 < half - 0.5f) g.DrawLine(pen, At(g1), At(half));
        }
        var arrowLen = Math.Clamp(len * 0.16f, 4.5f, 9f);
        DrawArrow(g, pen, a1, new PointF(-u.X, -u.Y), arrowLen);
        DrawArrow(g, pen, b1, u, arrowLen);
        DrawLabelText(g, ft, ts, labelCenter, l.TextAngle, color, highlight);
    }

    private static void PaintRadiusDimension(UiGraphics g, AnnotationLayout l, FormattedText ft,
        Color color, bool highlight)
    {
        using var pen = new Pen(color, highlight ? 1.8f : 1.35f);
        var center = l.P0;
        var rim = l.P1;
        var dx = rim.X - center.X;
        var dy = rim.Y - center.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        var edge = NearestOnLabel(rim, l);
        if (Dist(rim, edge) > 1f) g.DrawLine(pen, rim, edge);
        if (len > 1f)
        {
            var u = new PointF(dx / len, dy / len);
            var arrowLen = Math.Clamp(len * 0.16f, 4.5f, 9f);
            DrawArrow(g, pen, rim, new PointF(-u.X, -u.Y), arrowLen);
        }
        DrawLabelText(g, ft, l.TextSize, l.LabelCenter, l.TextAngle, color, highlight);
    }

    private static void PaintDiameterDimension(UiGraphics g, AnnotationLayout l, FormattedText ft,
        Color color, bool highlight)
    {
        using var pen = new Pen(color, highlight ? 1.8f : 1.35f);
        var a = l.P0;
        var b = l.P1;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len > 0.5f)
        {
            var u = new PointF(dx / len, dy / len);
            var arrowLen = Math.Clamp(len * 0.14f, 4.5f, 9f);
            var gap = Math.Min(arrowLen * 0.9f, len * 0.25f);
            g.DrawLine(pen, new PointF(a.X + u.X * gap, a.Y + u.Y * gap),
                new PointF(b.X - u.X * gap, b.Y - u.Y * gap));
            DrawArrow(g, pen, a, new PointF(-u.X, -u.Y), arrowLen);
            DrawArrow(g, pen, b, u, arrowLen);
            var mid = Mid(a, b);
            var rx = l.LabelCenter.X - mid.X;
            var ry = l.LabelCenter.Y - mid.Y;
            var along = rx * u.X + ry * u.Y;
            var perp = rx * -u.Y + ry * u.X;
            var nearLine = MathF.Abs(perp) <= l.TextSize.Height / 2f + 8f
                && MathF.Abs(along) <= len / 2f + l.TextSize.Width / 2f + 4f;
            if (!nearLine)
            {
                var from = NearestOnSegment(l.LabelCenter, a, b);
                var to = NearestOnLabel(from, l);
                if (Dist(from, to) > 1f) g.DrawLine(pen, from, to);
            }
        }
        DrawLabelText(g, ft, l.TextSize, l.LabelCenter, l.TextAngle, color, highlight);
    }

    private static void PaintAngleDimension(UiGraphics g, AnnotationLayout l, FormattedText ft,
        Color color, bool highlight)
    {
        using var pen = new Pen(color, highlight ? 1.8f : 1.35f);
        var v = l.P0;
        var r = l.ArcRadius;
        var a0 = MathF.Atan2(l.RayU.Y, l.RayU.X);
        var sweep = l.Sweep;
        var end = a0 + sweep;
        var sign = sweep >= 0 ? 1f : -1f;
        const float over = 5f;
        PointF OnRay(PointF d, float dist) => new(v.X + d.X * dist, v.Y + d.Y * dist);
        g.DrawLine(pen, v, OnRay(l.RayU, r + over));
        g.DrawLine(pen, v, OnRay(l.RayV, r + over));
        var steps = Math.Max(8, (int)MathF.Ceiling(MathF.Abs(sweep) / (MathF.PI / 28f)));
        var pts = new PointF[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var ang = a0 + sweep * i / steps;
            pts[i] = new PointF(v.X + MathF.Cos(ang) * r, v.Y + MathF.Sin(ang) * r);
        }
        g.DrawPolygon(pen, pts);
        var arrowLen = Math.Clamp(r * 0.14f, 4.5f, 9f);
        DrawArrow(g, pen, pts[0], new PointF(sign * MathF.Sin(a0), -sign * MathF.Cos(a0)), arrowLen);
        DrawArrow(g, pen, pts[^1], new PointF(-sign * MathF.Sin(end), sign * MathF.Cos(end)), arrowLen);
        DrawLabelText(g, ft, l.TextSize, l.LabelCenter, 0f, color, highlight);
    }

    private static void PaintFallbackCallout(UiGraphics g, AnnotationLayout l, FormattedText ft,
        Color color, bool highlight)
    {
        using var pen = new Pen(color, highlight ? 1.8f : 1.35f);
        var anchor = l.Anchor;
        var end = NearestOnLabel(anchor, l);
        if (Dist(anchor, end) > 1f) g.DrawLine(pen, anchor, end);
        g.FillEllipse(pen.Brush, anchor.X - 2.2f, anchor.Y - 2.2f, 4.4f, 4.4f);
        DrawLabelText(g, ft, l.TextSize, l.LabelCenter, 0f, color, highlight);
    }

    private static void DrawArrow(UiGraphics g, Pen pen, PointF tip, PointF dir, float length)
    {
        var len = MathF.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        if (len < 1e-4f || length < 0.5f) return;
        var ux = dir.X / len;
        var uy = dir.Y / len;
        var bx = tip.X - ux * length;
        var by = tip.Y - uy * length;
        var half = length * 0.36f;
        var nx = -uy * half;
        var ny = ux * half;
        g.FillPolygon(pen.Brush, new[]
        {
            tip,
            new PointF(bx + nx, by + ny),
            new PointF(bx - nx, by - ny),
        });
    }

    private static void DrawLabelText(UiGraphics g, FormattedText ft, SizeF ts, PointF center, float angle,
        Color color, bool highlight)
    {
        var state = g.Save();
        g.TranslateTransform(center.X, center.Y);
        if (MathF.Abs(angle) > 1e-5f) g.RotateTransform(angle * 180f / MathF.PI);
        if (highlight)
        {
            using var bg = new SolidBrush(ThreeDTheme.Color("--panel", 230));
            using var border = new Pen(color, 1f);
            g.FillRectangle(bg, -ts.Width / 2f - 4f, -ts.Height / 2f - 2f, ts.Width + 8f, ts.Height + 4f);
            g.DrawRectangle(border, -ts.Width / 2f - 4f, -ts.Height / 2f - 2f, ts.Width + 8f, ts.Height + 4f);
        }
        g.DrawText(ft, -ts.Width / 2.0, -ts.Height / 2.0);
        g.Restore(state);
    }

    private static PointF NearestOnLabel(PointF p, AnnotationLayout l)
    {
        var dx = p.X - l.LabelCenter.X;
        var dy = p.Y - l.LabelCenter.Y;
        var cos = MathF.Cos(l.TextAngle);
        var sin = MathF.Sin(l.TextAngle);
        var lx = dx * cos + dy * sin;
        var ly = -dx * sin + dy * cos;
        var hw = l.TextSize.Width / 2f + 3f;
        var hh = l.TextSize.Height / 2f + 2f;
        lx = Math.Clamp(lx, -hw, hw);
        ly = Math.Clamp(ly, -hh, hh);
        return new PointF(l.LabelCenter.X + lx * cos - ly * sin,
            l.LabelCenter.Y + lx * sin + ly * cos);
    }

    private static PointF NearestOnSegment(PointF p, PointF a, PointF b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len2 = dx * dx + dy * dy;
        if (len2 < 1e-6f) return a;
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0f, 1f);
        return new PointF(a.X + dx * t, a.Y + dy * t);
    }

    private static float Dist(PointF a, PointF b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static bool HitLabel(AnnotationLayout l, float x, float y)
    {
        var dx = x - l.LabelCenter.X;
        var dy = y - l.LabelCenter.Y;
        var cos = MathF.Cos(l.TextAngle);
        var sin = MathF.Sin(l.TextAngle);
        var lx = dx * cos + dy * sin;
        var ly = -dx * sin + dy * cos;
        return MathF.Abs(lx) <= l.TextSize.Width / 2f + 5f
            && MathF.Abs(ly) <= l.TextSize.Height / 2f + 4f;
    }

    private static bool FiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static void PaintEnvelope(UiGraphics g, BBox box, Camera camera, float width, float height,
        PartDocument doc, Font font, Color color)
    {
        var min = box.Min;
        var max = box.Max;
        if (!FiniteVec(min) || !FiniteVec(max)) return;
        var vp = camera.ViewProj();
        bool Project(Vec3 p, out PointF q)
        {
            q = default;
            var clipW = vp[3] * p.X + vp[7] * p.Y + vp[11] * p.Z + vp[15];
            if (clipW <= 1e-6) return false;
            var (px, py, depth) = camera.Project(p, vp);
            if (!double.IsFinite(px) || !double.IsFinite(py) || depth < -1 || depth > 1) return false;
            q = new PointF((float)px, (float)py);
            return true;
        }
        var corners = new Vec3[8];
        var pts = new PointF[8];
        var valid = new bool[8];
        var any = false;
        for (var i = 0; i < 8; i++)
        {
            corners[i] = new Vec3(
                (i & 1) == 0 ? min.X : max.X,
                (i & 2) == 0 ? min.Y : max.Y,
                (i & 4) == 0 ? min.Z : max.Z);
            valid[i] = Project(corners[i], out pts[i]);
            any |= valid[i];
        }
        if (!any) return;
        var boxCenter = new Vec3((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
        var refCenter = Project(boxCenter, out var projected) ? projected : new PointF(width / 2f, height / 2f);
        var edges = new (int A, int B)[]
        {
            (0, 1), (2, 3), (4, 5), (6, 7),
            (0, 2), (1, 3), (4, 6), (5, 7),
            (0, 4), (1, 5), (2, 6), (3, 7),
        };
        using (var pen = new Pen(ThreeDTheme.Color("--success", 225), 1.5f)
        {
            DashStyle = DashStyle.Custom,
            DashPattern = new[] { 4f, 3f },
        })
        {
            foreach (var (ea, eb) in edges)
            {
                if (valid[ea] && valid[eb]) g.DrawLine(pen, pts[ea], pts[eb]);
            }
        }
        for (var axis = 0; axis < 3; axis++)
        {
            var length = axis switch
            {
                0 => max.X - min.X,
                1 => max.Y - min.Y,
                _ => max.Z - min.Z,
            };
            if (!double.IsFinite(length) || length <= 1e-9) continue;
            var found = false;
            var bestScore = -1f;
            var bestA = default(Vec3);
            var bestB = default(Vec3);
            for (var i = 0; i < 8; i++)
            {
                if ((i & (1 << axis)) != 0) continue;
                var j = i | (1 << axis);
                if (!valid[i] || !valid[j]) continue;
                var mx = (pts[i].X + pts[j].X) / 2f;
                var my = (pts[i].Y + pts[j].Y) / 2f;
                var dx = mx - refCenter.X;
                var dy = my - refCenter.Y;
                var score = dx * dx + dy * dy;
                if (score <= bestScore) continue;
                bestScore = score;
                found = true;
                bestA = corners[i];
                bestB = corners[j];
            }
            if (!found) continue;
            if (!Project(bestA, out var pa) || !Project(bestB, out var pb)) continue;
            var label = MeasureAnnotation.FormatLabel(new MeasureAnnotation
            {
                Kind = MeasureAnnotationKind.Distance,
                Value = length,
                A = bestA,
                B = bestB,
            }, doc);
            if (string.IsNullOrWhiteSpace(label)) continue;
            var measure = WpfText.Make(label, font, Color.Black, g.PixelsPerDip, false, false, 0);
            var ts = new SizeF((float)measure.WidthIncludingTrailingWhitespace, (float)measure.Height);
            if (!BuildLinear(pa, pb, ts, Vec2.Zero, refCenter, 32f, out var linear, out _, out var labelCenter)
                || linear is null)
                continue;
            var ft = WpfText.Make(label, font, color, g.PixelsPerDip, false, false, 0);
            PaintLinearDimension(g, linear, ft, ts, labelCenter, color, false);
        }
    }

    private void DrawVertices()
    {
        var t = renderer.Theme;
        var pos = new List<float>();
        var col = new List<byte>();
        void Add(SelItem? it, double[] c)
        {
            if (it == null || (it.Kind != SelKinds.Vertex && it.Kind != SelKinds.SectionVertex)) return;
            pos.Add((float)it.P.X); pos.Add((float)it.P.Y); pos.Add((float)it.P.Z);
            col.Add((byte)Math.Round(c[0] * 255)); col.Add((byte)Math.Round(c[1] * 255)); col.Add((byte)Math.Round(c[2] * 255)); col.Add(255);
        }
        Add(session.Selection.Hover, t.Hover);
        foreach (var it in session.Selection.Items) Add(it, t.Selection);
        foreach (var it in ExtraHighlights()) Add(it, t.Selection);
        var n = pos.Count / 3;
        if (n == 0)
        {
            renderer.SetPoints("vertices", null);
            return;
        }
        var sizeStyle = new float[n * 2];
        for (var i = 0; i < n; i++) { sizeStyle[i * 2] = 9; sizeStyle[i * 2 + 1] = 1; }
        renderer.SetPoints("vertices", new PointBatch
        {
            Positions = pos.ToArray(), Colors = col.ToArray(), SizeStyle = sizeStyle, Depth = "always", Order = 6,
        });
    }

    private void DrawOrigin()
    {
        originPx = renderer.Camera.PixelSize;
        if (ShowOrigin)
        {
            var L = renderer.Camera.PixelSize * 34;
            var pos = new float[] { 0, 0, 0, (float)L, 0, 0, 0, 0, 0, 0, (float)L, 0, 0, 0, 0, 0, 0, (float)L };
            var cols = new byte[] { 211, 58, 44, 255, 44, 155, 69, 255, 47, 99, 214, 255 };
            renderer.SetLines("origin", new LineBatch { Positions = pos, Colors = cols, Width = 1.6, Depth = "always", Order = 5 });
            var sel = originSel;
            var c = sel
                ? new byte[] { (byte)Math.Round(selectionColor[0] * 255), (byte)Math.Round(selectionColor[1] * 255), (byte)Math.Round(selectionColor[2] * 255), 255 }
                : new byte[] { 200, 50, 40, 255 };
            renderer.SetPoints("origin", new PointBatch
            {
                Positions = new float[] { 0, 0, 0 }, Colors = c, SizeStyle = new float[] { 8, 2 }, Depth = "always", Order = 5,
            });
        }
        else
        {
            renderer.SetLines("origin", null);
            renderer.SetPoints("origin", null);
        }
    }

    private void DrawPlanes()
    {
        planes.Clear();
        var b = session.Bbox;
        var diag = b != null
            ? Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z))
            : 0;
        var radius = b != null ? Math.Max(20, diag * 0.6) : 40;
        var center = b != null ? new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2) : Vec3.Zero;
        static Frame OnPlane(Frame fr, Vec3 c)
        {
            var d = Vec.Dot(Vec.Sub(c, fr.O), fr.N);
            return fr with { O = Vec.Sub(c, Vec.Scale(fr.N, d)) };
        }
        var hover = session.Selection.Hover;
        var extra = ExtraHighlights();
        bool IsShown(SelItem it) => session.Selection.Has(it) || (hover != null && SameItemJson(hover, it)) || extra.Any(x => SameItemJson(x, it));
        double[] PlaneColor(SelItem item)
        {
            if (session.Selection.Has(item) || extra.Any(x => x.Kind == SelKinds.Plane && item.Kind == SelKinds.Plane && SameRef(x.Ref, item.Ref)))
                return selectionColor;
            if (hover != null && SameItemJson(hover, item)) return renderer.Theme.Hover;
            return new double[] { 0.44, 0.6, 0.88 };
        }
        foreach (var k in new[] { BasePlane.front, BasePlane.top, BasePlane.right })
        {
            var item = SelItem.Plane(PlaneRef.OfBase(k));
            var wanted = ShowPlanes || IsShown(item) || (BasePlaneVisibleOf?.Invoke(k) ?? false);
            if (wanted)
                planes.Add(new PlaneVis { Key = k.ToString(), Item = item, Frame = OnPlane(Planes.BASE_FRAMES[k], center), Half = radius });
        }

        var triPos = new List<float>();
        var triCol = new List<byte>();
        var linePos = new List<float>();
        var lineCol = new List<byte>();
        foreach (var p in planes)
        {
            var f = p.Frame;
            var s = p.Half;
            var c = new[]
            {
                Vec.ToWorld(f, new Vec2(-s, -s)), Vec.ToWorld(f, new Vec2(s, -s)),
                Vec.ToWorld(f, new Vec2(s, s)), Vec.ToWorld(f, new Vec2(-s, s)),
            };
            var col = PlaneColor(p.Item);
            var selected = col[0] != 0.44;
            foreach (var i in new[] { 0, 1, 2, 0, 2, 3 })
            {
                triPos.Add((float)c[i].X); triPos.Add((float)c[i].Y); triPos.Add((float)c[i].Z);
                triCol.Add((byte)Math.Round(col[0] * 255)); triCol.Add((byte)Math.Round(col[1] * 255)); triCol.Add((byte)Math.Round(col[2] * 255));
                triCol.Add(selected ? (byte)46 : (byte)26);
            }
            for (var i = 0; i < 4; i++)
            {
                var a = c[i];
                var bb = c[(i + 1) % 4];
                linePos.Add((float)a.X); linePos.Add((float)a.Y); linePos.Add((float)a.Z);
                linePos.Add((float)bb.X); linePos.Add((float)bb.Y); linePos.Add((float)bb.Z);
                lineCol.Add((byte)Math.Round(col[0] * 255)); lineCol.Add((byte)Math.Round(col[1] * 255)); lineCol.Add((byte)Math.Round(col[2] * 255)); lineCol.Add(255);
            }
        }
        renderer.SetTris("planes", triPos.Count > 0 ? new TriBatch { Positions = triPos.ToArray(), Colors = triCol.ToArray(), Depth = "test", Order = 0 } : null);
        renderer.SetLines("planes", linePos.Count > 0 ? new LineBatch
        {
            Positions = linePos.ToArray(), Colors = lineCol.ToArray(), Width = 1.2, Depth = "test", Order = 0, Clip = false,
        } : null);
    }

    private void DrawDatums()
    {
        var selectedIds = new HashSet<string>();
        foreach (var it in session.Selection.Items)
            if (SelItem.IsDatumKind(it.Kind)) selectedIds.Add(it.Name);
        foreach (var it in ExtraHighlights())
            if (SelItem.IsDatumKind(it.Kind)) selectedIds.Add(it.Name);
        var hover = session.Selection.Hover;
        var hoverId = hover != null && SelItem.IsDatumKind(hover.Kind) ? hover.Name : null;
        DatumVisuals.Draw(renderer, session.Store.Doc.Datums, session.Bbox, selectedIds, hoverId);
    }

    /// <summary>What zoom to fit and the standard views frame: the solid and visible PMI, or what the view shows without them.</summary>
    private SceneBoundingSphere? FitSphere()
    {
        var b = session.Bbox;
        if (PmiWorldBox() is { } pmi)
        {
            b = b == null
                ? new BBox { Min = pmi.Min, Max = pmi.Max }
                : new BBox
                {
                    Min = new Vec3(Math.Min(b.Min.X, pmi.Min.X), Math.Min(b.Min.Y, pmi.Min.Y), Math.Min(b.Min.Z, pmi.Min.Z)),
                    Max = new Vec3(Math.Max(b.Max.X, pmi.Max.X), Math.Max(b.Max.Y, pmi.Max.Y), Math.Max(b.Max.Z, pmi.Max.Z)),
                };
        }
        if (b == null) return renderer.Camera.SceneBounds;
        var center = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        var radius = Math.Sqrt((b.Max.X - b.Min.X) * (b.Max.X - b.Min.X) + (b.Max.Y - b.Min.Y) * (b.Max.Y - b.Min.Y) + (b.Max.Z - b.Min.Z) * (b.Max.Z - b.Min.Z)) / 2;
        return new SceneBoundingSphere(center, radius);
    }

    private BBox? PmiWorldBox()
    {
        var source = ShowPmi ? session.Pmi : null;
        if (source == null || source.IsEmpty) return null;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        var any = false;
        void Add(double x, double y, double z)
        {
            any = true;
            minX = Math.Min(minX, x); minY = Math.Min(minY, y); minZ = Math.Min(minZ, z);
            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); maxZ = Math.Max(maxZ, z);
        }
        var lines = source.Lines;
        for (var i = 0; i + 2 < lines.Length; i += 3) Add(lines[i], lines[i + 1], lines[i + 2]);
        var tris = source.Tris;
        for (var i = 0; i + 2 < tris.Length; i += 3) Add(tris[i], tris[i + 1], tris[i + 2]);
        foreach (var t in source.Texts) Add(t.Position.X, t.Position.Y, t.Position.Z);
        if (!any) return null;
        var import = session.PmiImport();
        var rotation = import?.Rotation is { } q ? Vec.QNormalize(q) : Quat.Identity;
        var offset = import?.Offset ?? Vec3.Zero;
        var scale = PartTransform.ScaleOf(import);
        if (PartTransform.IsIdentity(rotation) && offset == Vec3.Zero && PartTransform.IsUnitScale(scale))
            return new BBox { Min = new Vec3(minX, minY, minZ), Max = new Vec3(maxX, maxY, maxZ) };
        double wxMin = double.MaxValue, wyMin = double.MaxValue, wzMin = double.MaxValue;
        double wxMax = double.MinValue, wyMax = double.MinValue, wzMax = double.MinValue;
        for (var k = 0; k < 8; k++)
        {
            var p = new Vec3((k & 1) == 0 ? minX : maxX, (k & 2) == 0 ? minY : maxY, (k & 4) == 0 ? minZ : maxZ);
            var moved = Vec.Add(Vec.QRotate(rotation, p * scale), offset);
            wxMin = Math.Min(wxMin, moved.X); wyMin = Math.Min(wyMin, moved.Y); wzMin = Math.Min(wzMin, moved.Z);
            wxMax = Math.Max(wxMax, moved.X); wyMax = Math.Max(wyMax, moved.Y); wzMax = Math.Max(wzMax, moved.Z);
        }
        return new BBox { Min = new Vec3(wxMin, wyMin, wzMin), Max = new Vec3(wxMax, wyMax, wzMax) };
    }

    public Vec3 ModelCenter() => FitSphere()?.Center ?? renderer.Camera.Target;

    public double ModelRadius()
    {
        var r = FitSphere()?.Radius ?? 0;
        return r > 0 ? Math.Max(r, 1e-3) : 50;
    }

    private static bool SameView(CameraState a, CameraState b) =>
        a.Ortho == b.Ortho && a.Distance == b.Distance && Vec.Dist(a.Target, b.Target) < 1e-9
        && Math.Abs(a.Rot.X * b.Rot.X + a.Rot.Y * b.Rot.Y + a.Rot.Z * b.Rot.Z + a.Rot.W * b.Rot.W) > 1 - 1e-9;

    public void PushHistory()
    {
        // Mid-animation, the view being left is the one the camera was heading to.
        var now = renderer.Camera.Goal();
        if (history.Count > 0 && SameView(history[^1], now)) return;
        history.Add(now);
        if (history.Count > 30) history.RemoveAt(0);
    }

    public void ClearHistory() => history.Clear();

    /// <summary>The view history of the window being left, to be put back on return.</summary>
    public List<CameraState> SaveHistory() => new(history);

    public void RestoreHistory(List<CameraState> saved)
    {
        history.Clear();
        history.AddRange(saved);
        if (history.Count > 30) history.RemoveRange(0, history.Count - 30);
    }

    public void PreviousView()
    {
        var cam = renderer.Camera;
        var now = cam.Goal();
        CameraState? s = null;
        while (history.Count > 0)
        {
            var c = history[^1];
            history.RemoveAt(history.Count - 1);
            if (!SameView(c, now)) { s = c; break; }
        }
        if (s == null) return;
        // A view left in orthographic, seen now in perspective: framed at the surface
        // in the middle as when switching projection.
        if (s.Ortho && !cam.Ortho)
        {
            cam.SetState(s);
            TogglePerspective();
            return;
        }
        // Orientation, position and zoom go back; the projection is a display setting and stays.
        cam.AnimateTo(s with { Ortho = cam.Ortho });
    }

    public void SetView(string name, bool animate = true, bool remember = true)
    {
        if (!Camera.Views.TryGetValue(name, out var rot)) return;
        if (remember) PushHistory();
        var st = renderer.Camera.FitState(ModelCenter(), ModelRadius(), rot);
        annoBaseDist = st.Distance;
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void ZoomToFit(bool animate = true, bool remember = true)
    {
        if (remember) PushHistory();
        var st = renderer.Camera.FitState(ModelCenter(), ModelRadius());
        annoBaseDist = st.Distance;
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void NormalTo(Frame fr, bool animate = true)
    {
        PushHistory();
        var rot = Camera.NormalTo(fr.N, fr.X);
        var center = session.Bbox != null ? ModelCenter() : fr.O;
        var proj = Vec.Sub(center, Vec.Scale(fr.N, Vec.Dot(Vec.Sub(center, fr.O), fr.N)));
        var st = renderer.Camera.FitState(proj, ModelRadius(), rot);
        annoBaseDist = st.Distance;
        if (animate) renderer.Camera.AnimateTo(st);
        else renderer.Camera.SetState(st);
    }

    public void TogglePerspective()
    {
        var cam = renderer.Camera;
        if (cam.Ortho && !cam.Animating)
        {
            var p = renderer.Pick(cam.Width / 2, cam.Height / 2, new PickWant(Face: true, Edge: false, Vertex: false), 0)?.Point;
            if (p is Vec3 pt) cam.Target = Vec.Add(cam.Target, Vec.Scale(cam.Back, Vec.Dot(Vec.Sub(pt, cam.Target), cam.Back)));
        }
        cam.Ortho = !cam.Ortho;
        cam.OnChange();
    }

    public void ZoomBy(double f)
    {
        var cam = renderer.Camera;
        FocusZoomAt(cam.Width / 2, cam.Height / 2);
        cam.ZoomAt(f, cam.Width / 2, cam.Height / 2);
    }

    public void RotateView(string axis, double angle)
    {
        var cam = renderer.Camera;
        var st = cam.Goal();
        var tmp = new Camera();
        tmp.SetState(st);
        var a = axis == "right" ? tmp.Right : axis == "up" ? tmp.Up : tmp.Back;
        tmp.RotateAbout(Vec.QAxisAngle(a, angle), ModelCenter());
        cam.AnimateTo(tmp.State() with { Ortho = st.Ortho }, 180);
    }

    // ---- picking ----

    /// <summary>Picks model geometry and visible reference geometry under the cursor.</summary>
    public SelItem? PickItem(double x, double y, PickFilter? f = null)
    {
        if (ShowingCache) return null;
        f ??= FilterOf?.Invoke() ?? AllPick;
        var want = new PickWant(f.Face, f.Edge, f.Vertex);
        var hit = want.Face || want.Edge || want.Vertex ? renderer.Pick(x, y, want) : null;
        var item = ItemFromHit(x, y, f, hit, out var point);
        LastPoint = point ?? hit?.Point;
        return item;
    }

    /// <summary>Combines a renderer pick with tests for planes, the origin and section geometry.</summary>
    private SelItem? ItemFromHit(double x, double y, PickFilter f, PickHit? hit, out Vec3? point)
    {
        point = null;
        var cam = renderer.Camera;
        var ray = cam.Ray(x, y);
        // A face that may not be picked still hides the planes behind it.
        var hitDist = hit?.Point is Vec3 hp ? Vec.Dot(Vec.Sub(hp, ray.O), ray.D) : double.PositiveInfinity;
        if (hit != null && hit.Kind == "face" && f.PlanarOnly
            && (hit.Index < 0 || hit.Index >= session.Faces.Count || session.Faces[hit.Index].Normal == null)) hit = null;
        if (hit != null && f.RadiusOnly)
        {
            if (hit.Kind == "face" && (hit.Index < 0 || hit.Index >= session.Faces.Count
                || session.Faces[hit.Index].Radius is not double fr || fr == 0)) hit = null;
            else if (hit.Kind == "edge" && (hit.Index < 0 || hit.Index >= session.Edges.Count
                || session.Edges[hit.Index].Radius is not double er || er == 0)) hit = null;
        }
        if (hit != null && hit.Kind == "edge" && f.LinearOnly
            && (hit.Index < 0 || hit.Index >= session.Edges.Count || session.Edges[hit.Index].Dir == null)) hit = null;
        // Origin and axes first: tiny targets.
        if (f.Plane && ShowOrigin)
        {
            var o = cam.Project(Vec3.Zero);
            if (Math.Sqrt((o.X - x) * (o.X - x) + (o.Y - y) * (o.Y - y)) < 9) return SelItem.Origin();
        }
        if ((f.DatumAxis || f.DatumPoint) && session.Store.Doc.Datums is { Count: > 0 } datumItems)
        {
            var hitRadius = DatumVisuals.DisplayHalf(session.Bbox);
            var around = DatumVisuals.CenterOf(session.Bbox);
            double best = double.PositiveInfinity;
            SelItem? bestDatum = null;
            foreach (var d in datumItems)
            {
                if (d == null || !d.IsValid) continue;
                if (d.Kind == DatumKind.Axis && f.DatumAxis)
                {
                    var span = DatumGeometry.AxisSpan(d, hitRadius * 1.15, around);
                    var (ax, ay, _) = cam.Project(span.A);
                    var (bx, by, _) = cam.Project(span.B);
                    if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(bx) || !double.IsFinite(by)) continue;
                    var dist = DistToSegment2D(x, y, ax, ay, bx, by, out _);
                    if (dist <= 6 && dist < best)
                    {
                        best = dist;
                        bestDatum = SelItem.DatumAxis(d.Id, d.Origin);
                    }
                }
                else if (d.Kind == DatumKind.Point && f.DatumPoint)
                {
                    var (px, py, _) = cam.Project(d.Origin);
                    if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
                    var dist = Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                    if (dist <= 9 && dist < best)
                    {
                        best = dist;
                        bestDatum = SelItem.DatumPoint(d.Id, d.Origin);
                    }
                }
            }
            if (bestDatum != null) return bestDatum;
        }
        if (f.Plane || f.DatumPlane)
        {
            double bestT = double.PositiveInfinity;
            SelItem? best = null;
            if (f.Plane && planes.Count > 0)
            {
                foreach (var p in planes)
                {
                    var t = Vec.RayPlaneT(p.Frame, ray.O, ray.D);
                    if (t == null || t < 0) continue;
                    var w = Vec.Add(ray.O, Vec.Scale(ray.D, t.Value));
                    var d = Vec.Sub(w, p.Frame.O);
                    if (Math.Abs(Vec.Dot(d, p.Frame.X)) > p.Half || Math.Abs(Vec.Dot(d, p.Frame.Y)) > p.Half) continue;
                    // Prefer planes seen edge-on less; only take them when in front of the model.
                    if (t < bestT && t < hitDist + 1e-6) { best = p.Item; bestT = t.Value; }
                }
            }
            if (f.DatumPlane && session.Store.Doc.Datums is { Count: > 0 } planeDatums)
            {
                var half = DatumVisuals.DisplayHalf(session.Bbox);
                var center = DatumVisuals.CenterOf(session.Bbox);
                foreach (var d in planeDatums)
                {
                    if (d == null || !d.IsValid || d.Kind != DatumKind.Plane) continue;
                    var frame = DatumGeometry.PlaneFrame(d, center);
                    var t = Vec.RayPlaneT(frame, ray.O, ray.D);
                    if (t == null || t < 0) continue;
                    var w = Vec.Add(ray.O, Vec.Scale(ray.D, t.Value));
                    var local = Vec.Sub(w, frame.O);
                    if (Math.Abs(Vec.Dot(local, frame.X)) > half || Math.Abs(Vec.Dot(local, frame.Y)) > half) continue;
                    if (t < bestT && t < hitDist + 1e-6)
                    {
                        best = SelItem.DatumPlane(d.Id, w);
                        bestT = t.Value;
                    }
                }
            }
            if (best != null) return best;
        }
        if (renderer.HasSection && (f.Face || f.Edge || f.Vertex))
        {
            var sectionItem = PickSection(x, y, f, ray, out var sectionPoint);
            if (sectionItem != null)
            {
                point = sectionPoint;
                return sectionItem;
            }
        }
        if (hit == null) return null;
        if (hit.Kind == "face") return SelItem.Face(hit.Index, hit.Index >= 0 && hit.Index < session.Faces.Count ? session.Faces[hit.Index].Name : "");
        if (hit.Kind == "edge") return SelItem.Edge(hit.Index, hit.Index >= 0 && hit.Index < session.Edges.Count ? session.Edges[hit.Index].Name : "");
        if (hit.Kind == "vertex")
        {
            var v = session.Mesh?.Vertices;
            if (v == null || hit.Index < 0 || hit.Index * 3 + 2 >= v.Length) return null;
            return SelItem.Vertex(new Vec3(v[hit.Index * 3], v[hit.Index * 3 + 1], v[hit.Index * 3 + 2]));
        }
        return null;
    }

    private const double SectionVertexPickPx = 8;
    private const double SectionEdgePickPx = 6;

    private bool SectionPointVisible(Vec3 world)
    {
        var cam = renderer.Camera;
        var (px, py, _) = cam.Project(world);
        return double.IsFinite(px) && double.IsFinite(py) && px >= 0 && py >= 0 && px <= cam.Width && py <= cam.Height;
    }

    private bool SectionFacingCamera(SectionModel model)
    {
        var cam = renderer.Camera;
        // The cut face is only drawn on the side of the plane the clip removes.
        if (cam.Ortho) return Vec.Dot(model.Normal, cam.Back) > 1e-9;
        return Vec.Dot(model.Normal, cam.Eye) - model.Offset > 0;
    }

    private static double DistToSegment2D(double x, double y, double ax, double ay, double bx, double by, out double t)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var len2 = dx * dx + dy * dy;
        if (len2 <= 1e-12)
        {
            t = 0;
            return Math.Sqrt((x - ax) * (x - ax) + (y - ay) * (y - ay));
        }
        t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len2, 0, 1);
        var qx = ax + dx * t;
        var qy = ay + dy * t;
        return Math.Sqrt((x - qx) * (x - qx) + (y - qy) * (y - qy));
    }

    /// <summary>Picks the active section planes' faces, edges and corner vertices under the cursor.</summary>
    private SelItem? PickSection(double x, double y, PickFilter f, (Vec3 O, Vec3 D) ray, out Vec3? point)
    {
        point = null;
        var sections = renderer.Sections;
        if (sections.Count == 0) return null;
        var entries = new List<SectionPickEntry>();
        for (var i = 0; i < sections.Count; i++)
        {
            var model = session.SectionFor(sections[i]);
            if (model == null || !model.HasGeometry) continue;
            if (!SectionFacingCamera(model)) continue;
            var token = session.SectionToken(model);
            if (token.Length == 0) continue;
            entries.Add(new SectionPickEntry { Index = i, Model = model, Token = token });
        }
        if (entries.Count == 0) return null;
        var cam = renderer.Camera;
        var vp = cam.ViewProj();
        var allowFace = (f.Face || f.PlanarOnly) && !f.RadiusOnly;

        if (f.Vertex)
        {
            var candidates = new List<(double Dist, SectionPickEntry Entry, SectionVertexInfo Vertex)>();
            foreach (var entry in entries)
            {
                foreach (var v in entry.Model.Vertices)
                {
                    var (px, py, _) = cam.Project(v.P, vp);
                    if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
                    var d = Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                    if (d > SectionVertexPickPx) continue;
                    if (Vec.Dot(Vec.Sub(v.P, ray.O), ray.D) <= 0) continue;
                    if (OutsideOtherSections(sections, entry.Index, v.P)) continue;
                    candidates.Add((d, entry, v));
                }
            }
            candidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            foreach (var c in candidates)
            {
                if (!SectionPointVisible(c.Vertex.P)) continue;
                point = c.Vertex.P;
                return SelItem.SectionVertex(c.Vertex.Index, c.Vertex.Name, c.Entry.Token, c.Vertex.P);
            }
        }

        if (f.Edge)
        {
            var candidates = new List<(double Dist, SectionPickEntry Entry, int Index, Vec3 World)>();
            foreach (var entry in entries)
            {
                var model = entry.Model;
                foreach (var e in model.Edges)
                {
                    if (f.RadiusOnly)
                    {
                        if (e.Radius is not double er || er == 0) continue;
                    }
                    else if (f.LinearOnly && e.Dir == null) continue;
                    double bestDist = double.MaxValue;
                    var bestWorld = default(Vec3);
                    void Check(Vec3 a, Vec3 b)
                    {
                        if (sections.Count > 1 && !ClipSegmentToOtherSections(sections, entry.Index, ref a, ref b)) return;
                        var (ax, ay, _) = cam.Project(a, vp);
                        var (bx, by, _) = cam.Project(b, vp);
                        if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(bx) || !double.IsFinite(by)) return;
                        var d = DistToSegment2D(x, y, ax, ay, bx, by, out var t);
                        if (d > SectionEdgePickPx || d >= bestDist) return;
                        var w = Vec.Lerp(a, b, t);
                        if (Vec.Dot(Vec.Sub(w, ray.O), ray.D) <= 0) return;
                        bestDist = d;
                        bestWorld = w;
                    }
                    foreach (var poly in e.Polylines)
                    {
                        for (var i = 0; i + 1 < poly.Length; i++) Check(poly[i], poly[i + 1]);
                        if (e.Closed && e.Polylines.Count == 1 && poly.Length > 2) Check(poly[^1], poly[0]);
                    }
                    if (bestDist <= SectionEdgePickPx) candidates.Add((bestDist, entry, e.Index, bestWorld));
                }
            }
            candidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            var maxProbes = Math.Min(candidates.Count, 16);
            for (var i = 0; i < maxProbes; i++)
            {
                var c = candidates[i];
                if (!SectionPointVisible(c.World)) continue;
                var e = c.Entry.Model.Edges[c.Index];
                point = c.World;
                return SelItem.SectionEdge(e.Index, e.Name, c.Entry.Token, c.World);
            }
        }

        if (allowFace)
        {
            double bestT = double.PositiveInfinity;
            SectionPickEntry? bestEntry = null;
            SectionFaceInfo? bestFace = null;
            Vec3 bestW = default;
            foreach (var entry in entries)
            {
                var model = entry.Model;
                var denom = Vec.Dot(model.Normal, ray.D);
                if (Math.Abs(denom) <= 1e-9) continue;
                var t = (model.Offset - Vec.Dot(model.Normal, ray.O)) / denom;
                if (t <= 0 || t >= bestT) continue;
                var w = Vec.Add(ray.O, Vec.Scale(ray.D, t));
                if (OutsideOtherSections(sections, entry.Index, w)) continue;
                var face = model.FaceAt(w);
                if (face == null) continue;
                bestT = t;
                bestEntry = entry;
                bestFace = face;
                bestW = w;
            }
            if (bestFace != null && bestEntry != null)
            {
                point = bestW;
                return SelItem.SectionFace(bestFace.Index, bestFace.Name, bestEntry.Token, bestW);
            }
        }
        return null;
    }

    private void UpdateHover(double x, double y)
    {
        session.Selection.SetHover(PickItem(x, y));
    }

    private void QueueHover(double x, double y)
    {
        UpdateHover(x, y);
    }

    /// <summary>Projects a world point to view pixels.</summary>

    private Vec3 OrbitPivot(double x, double y)
    {
        var hit = renderer.Pick(x, y, new PickWant(Face: true, Edge: false, Vertex: false), 2);
        return hit?.Point ?? ModelCenter();
    }

    // ---- input ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        pointer = new Point(e.X, e.Y);
        pointerIn = true;
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        if (annotationDrag is { Placing: true })
        {
            swallowMouseUp = true;
            if (e.Button == MouseButtons.Left)
            {
                UpdateAnnotationDrag(x, y);
                EndAnnotationDrag(cancelled: false);
            }
            else if (e.Button == MouseButtons.Right)
            {
                EndAnnotationDrag(cancelled: true);
            }
            kind = GestureKind.None;
            return;
        }
        if (OverlayDown?.Invoke((float)x, (float)y) == true)
        {
            // Capture so the overlay (a HUD click, a splitter drag) sees the move and up anywhere.
            Capture = true;
            return;
        }
        if (e.Button == MouseButtons.Left && TryBeginAnnotationDrag(x, y))
        {
            kind = GestureKind.None;
            Capture = true;
            return;
        }
        if (e.Button == MouseButtons.Right && TryDeleteAnnotation(x, y))
        {
            kind = GestureKind.None;
            return;
        }
        BeginGesture(e.Button, x, y);
        Capture = true;
    }

    private VPEvent MakeEvent(double x, double y, int button, string nativeType)
    {
        var ray = renderer.Camera.Ray(x, y);
        return new VPEvent
        {
            X = x, Y = y, Button = button,
            Shift = (ModifierKeys & Keys.Shift) != 0,
            Ctrl = (ModifierKeys & Keys.Control) != 0,
            Alt = (ModifierKeys & Keys.Alt) != 0,
            RayO = ray.O, RayD = ray.D,
            PointerType = "mouse",
            NativeType = nativeType,
        };
    }

    private void BeginGesture(MouseButtons button, double x, double y)
    {
        var b = button == MouseButtons.Left ? 0 : button == MouseButtons.Middle ? 1 : button == MouseButtons.Right ? 2 : -1;
        if (b < 0) { kind = GestureKind.None; return; }
        var ev = MakeEvent(x, y, b, "pointerdown");
        // A plain left press on empty space starts a selection box; a press on the model still
        // orbits. A tool that wants clicks (measure, picks) keeps every drag for itself.
        var freeAtDown = b == 0 && Clicked == null && !ShowingCache && PickItem(x, y) == null;
        if (b == 1 || b == 2)
        {
            if (b == 1 && ev.Ctrl)
            {
                kind = GestureKind.Pan;
                gx = x; gy = y;
                BeginInteraction();
            }
            else if (b == 1 && ev.Shift)
            {
                kind = GestureKind.Zoom;
                gx = x; gy = y; gox = x; goy = y;
                FocusZoomAt(x, y);
                BeginInteraction();
            }
            else if (b == 2 && (ev.Ctrl || ev.Shift))
            {
                kind = GestureKind.Pan;
                gx = x; gy = y;
                BeginInteraction();
            }
            else
            {
                kind = GestureKind.Pending;
                gx = x; gy = y; gbutton = b; pendingEv = ev;
            }
            return;
        }
        // A left drag that starts on empty space draws a selection box: what the box covers is
        // selected, so Appearance can colour several faces at once. With Shift held the box can
        // also be started on the model itself, when the part fills the whole view.
        if (ev.Shift || freeAtDown)
        {
            kind = GestureKind.Rubber;
            rubber = (x, y, x, y);
            gx = x; gy = y; gbutton = 0; pendingEv = ev;
            return;
        }
        kind = GestureKind.Pending;
        gx = x; gy = y; gbutton = 0; pendingEv = ev;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        pointer = new Point(e.X, e.Y);
        pointerIn = true;
        if (annotationDrag != null)
        {
            UpdateAnnotationDrag(x, y);
            return;
        }
        if (kind == GestureKind.None)
        {
            // A wheel spin owns the pointer: a hover pick rasterises the model again for every mouse
            // move over the part, and during a zoom that pick is what the spin waits for. The wheel
            // wins, and the pre-selection comes back on the first move after the spin stops.
            if (WheelZooming)
            {
                session.Selection.SetHover(null);
                ClearAnnotationHover();
                return;
            }
            if (OverlayMove?.Invoke((float)x, (float)y) == true)
            {
                session.Selection.SetHover(null);
                ClearAnnotationHover();
                return;
            }
            UpdateAnnotationHover((float)x, (float)y);
            if (hoverAnnotation >= 0)
            {
                session.Selection.SetHover(null);
                return;
            }
            UpdateHover(x, y);
            return;
        }
        if (kind == GestureKind.Rubber)
        {
            rubber = rubber is { } rb ? (rb.X1, rb.Y1, x, y) : (gx, gy, x, y);
            Invalidate();
            return;
        }
        if (kind == GestureKind.Pending)
        {
            if (Math.Sqrt((x - gx) * (x - gx) + (y - gy) * (y - gy)) < DRAG_PX) return;
            kind = GestureKind.Orbit;
            pivot = OrbitPivot(gx, gy);
        }
        var cam = renderer.Camera;
        switch (kind)
        {
            case GestureKind.Orbit:
                cam.Orbit(x - gx, y - gy, pivot);
                gx = x; gy = y;
                break;
            case GestureKind.Pan:
                cam.Pan(x - gx, y - gy);
                gx = x; gy = y;
                break;
            case GestureKind.Zoom:
                cam.ZoomAt(Math.Exp((y - gy) * 0.01), gox, goy);
                gy = y;
                break;
        }
        if (kind != GestureKind.Pending)
        {
            renderer.SetInteractive(true);
            SetGestureQuality(true);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        pointer = new Point(e.X, e.Y);
        pointerIn = true;
        if (swallowMouseUp)
        {
            swallowMouseUp = false;
            return;
        }
        if (annotationDrag is { Placing: false })
        {
            UpdateAnnotationDrag(x, y);
            EndAnnotationDrag(cancelled: false);
            return;
        }
        var button = e.Button == MouseButtons.Left ? 0 : e.Button == MouseButtons.Middle ? 1 : e.Button == MouseButtons.Right ? 2 : -1;
        EndGesture(x, y, button, e.Location, cancelled: false);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        // Deactivating the window keeps the placement alive until the user clicks back inside the view.
        if (annotationDrag is { Placing: true } && System.Windows.Window.GetWindow(this)?.IsActive == true)
            EndAnnotationDrag(cancelled: false);
    }

    private void ClearAnnotationHover()
    {
        if (hoverAnnotation == -1) return;
        hoverAnnotation = -1;
        if (annotationDrag == null && Cursor == Cursors.SizeAll) Cursor = Cursors.Default;
        Invalidate();
    }

    private void UpdateAnnotationHover(float x, float y)
    {
        var layouts = BuildAnnotationLayouts((float)renderer.Camera.Width, (float)renderer.Camera.Height,
            System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip, AnnoScale());
        var hit = -1;
        for (var i = layouts.Count - 1; i >= 0; i--)
        {
            if (!HitLabel(layouts[i], x, y)) continue;
            hit = layouts[i].Index;
            break;
        }
        var changed = hit != hoverAnnotation;
        hoverAnnotation = hit;
        Cursor = hit >= 0 ? Cursors.SizeAll : Cursors.Default;
        if (changed) Invalidate();
    }

    /// <summary>Lets a freshly created dimension follow the pointer until the user clicks to drop it.</summary>
    internal void BeginAnnotationPlacement(int index)
    {
        if (IsDisposed) return;
        var annotations = session.Store.Doc.MeasureAnnotations;
        if (annotations == null || index < 0 || index >= annotations.Count
            || annotations[index] is not { IsValid: true })
            return;
        pointer = PointToClient(Cursor.Position);
        pointerIn = true;
        var start = annotations[index].LabelOffset ?? Vec2.Zero;
        annotationDrag = new AnnotationDrag
        {
            Index = index,
            StartPointer = new PointF(pointer.X, pointer.Y),
            StartOffset = start,
            Offset = start,
            Placing = true,
        };
        hoverAnnotation = index;
        session.Selection.SetHover(null);
        Cursor = Cursors.SizeAll;
        Invalidate();
    }

    /// <summary>A right click on a dimension label removes that dimension; undo brings it back.</summary>
    private bool TryDeleteAnnotation(double x, double y)
    {
        var layouts = BuildAnnotationLayouts((float)renderer.Camera.Width, (float)renderer.Camera.Height,
            System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip, AnnoScale());
        for (var i = layouts.Count - 1; i >= 0; i--)
        {
            var l = layouts[i];
            if (!HitLabel(l, (float)x, (float)y)) continue;
            var index = l.Index;
            hoverAnnotation = -1;
            if (Cursor == Cursors.SizeAll) Cursor = Cursors.Default;
            session.Store.Change(Loc.T("Delete Dimension"), doc =>
            {
                var annotations = doc.MeasureAnnotations;
                if (annotations == null || index < 0 || index >= annotations.Count) return;
                annotations.RemoveAt(index);
            }, reason: "annotation");
            Invalidate();
            return true;
        }
        return false;
    }

    private bool TryBeginAnnotationDrag(double x, double y)
    {
        var layouts = BuildAnnotationLayouts((float)renderer.Camera.Width, (float)renderer.Camera.Height,
            System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip, AnnoScale());
        for (var i = layouts.Count - 1; i >= 0; i--)
        {
            var l = layouts[i];
            if (!HitLabel(l, (float)x, (float)y)) continue;
            var start = new Vec2(l.LabelCenter.X - l.DefaultCenter.X, l.LabelCenter.Y - l.DefaultCenter.Y);
            annotationDrag = new AnnotationDrag
            {
                Index = l.Index,
                StartPointer = new PointF((float)x, (float)y),
                StartOffset = start,
                Offset = start,
            };
            hoverAnnotation = l.Index;
            session.Selection.SetHover(null);
            Cursor = Cursors.SizeAll;
            Invalidate();
            return true;
        }
        return false;
    }

    private void UpdateAnnotationDrag(double x, double y)
    {
        if (annotationDrag is not { } drag) return;
        drag.Offset = new Vec2(
            drag.StartOffset.X + (x - drag.StartPointer.X),
            drag.StartOffset.Y + (y - drag.StartPointer.Y));
        Invalidate();
    }

    private void EndAnnotationDrag(bool cancelled)
    {
        var drag = annotationDrag;
        if (drag == null) return;
        annotationDrag = null;
        Capture = false;
        hoverAnnotation = -1;
        if (Cursor == Cursors.SizeAll) Cursor = Cursors.Default;
        Invalidate();
        if (cancelled) return;
        var moved = Math.Abs(drag.Offset.X - drag.StartOffset.X) > 0.01
            || Math.Abs(drag.Offset.Y - drag.StartOffset.Y) > 0.01;
        if (!moved) return;
        var index = drag.Index;
        var offset = drag.Offset;
        var nearZero = Math.Abs(offset.X) < 0.01 && Math.Abs(offset.Y) < 0.01;
        session.Store.Change(Loc.T("Move Dimension"), doc =>
        {
            var annotations = doc.MeasureAnnotations;
            if (annotations == null || index < 0 || index >= annotations.Count) return;
            var annotation = annotations[index];
            if (annotation == null) return;
            annotation.LabelOffset = nearZero ? null : offset;
        }, reason: "annotation");
    }

    private void EndGesture(double x, double y, int button, Point clientLocation, bool cancelled)
    {
        var g = kind;
        kind = GestureKind.None;
        Capture = false;
        ScheduleSettle();
        if (g == GestureKind.None)
        {
            OverlayUp?.Invoke((float)x, (float)y);
            return;
        }
        if (g == GestureKind.Orbit || g == GestureKind.Pan || g == GestureKind.Zoom)
        {
            QueueHover(x, y);
            return;
        }
        if (g == GestureKind.Rubber)
        {
            var box = rubber;
            rubber = null;
            Invalidate();
            if (!cancelled && box is { } area) EndBoxSelection(area, additive: (ModifierKeys & Keys.Control) != 0, x, y);
            return;
        }
        if (ShowingCache) return;
        var ev = MakeEvent(x, y, button, cancelled ? "pointercancel" : "pointerup");
        if (cancelled) return;
        if (g == GestureKind.Pending)
        {
            if (gbutton == 2)
            {
                var item = PickItem(x, y);
                ContextRequested?.Invoke(item, PointToScreen(clientLocation), ev);
                return;
            }
            if (gbutton != 0) return;
            DefaultClick(PickItem(x, y), ev);
        }
    }

    /// <summary>Draws the selection box being dragged, in the selection colour of the theme.</summary>
    private void PaintRubber(UiGraphics g)
    {
        if (rubber is not { } rb) return;
        var x = (float)Math.Min(rb.X1, rb.X2);
        var y = (float)Math.Min(rb.Y1, rb.Y2);
        var w = (float)Math.Abs(rb.X2 - rb.X1);
        var h = (float)Math.Abs(rb.Y2 - rb.Y1);
        if (w < 1 || h < 1) return;
        var color = ThreeDTheme.Color("--selection");
        using (var fill = new SolidBrush(ThreeDTheme.Color("--selection", 30)))
            g.FillRectangle(fill, x, y, w, h);
        using var pen = new Pen(color, 1.2f) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, x, y, w, h);
    }

    /// <summary>Selects every face the dragged box covers, so Appearance can colour them together;
    /// a box smaller than a drag is a plain click, which clears the selection.</summary>
    private void EndBoxSelection((double X1, double Y1, double X2, double Y2) box, bool additive, double x, double y)
    {
        var x1 = Math.Min(box.X1, box.X2);
        var x2 = Math.Max(box.X1, box.X2);
        var y1 = Math.Min(box.Y1, box.Y2);
        var y2 = Math.Max(box.Y1, box.Y2);
        if (x2 - x1 < DRAG_PX || y2 - y1 < DRAG_PX)
        {
            DefaultClick(PickItem(x, y), MakeEvent(x, y, 0, "pointerup"));
            return;
        }
        var picked = FacesInRect(x1, y1, x2, y2);
        if (picked.Count == 0)
        {
            if (!additive) session.Selection.Clear();
            return;
        }
        if (additive)
        {
            foreach (var item in picked) session.Selection.Add(item);
            return;
        }
        session.Selection.Set(picked);
    }

    /// <summary>Every face with at least one mesh vertex inside the view rectangle, hidden ones
    /// included, so a box drawn around the whole part selects all of it.</summary>
    private List<SelItem> FacesInRect(double x1, double y1, double x2, double y2)
    {
        var picked = new List<SelItem>();
        var faces = session.Faces;
        var mesh = session.Mesh;
        if (faces.Count == 0 || mesh == null) return picked;
        var vf = mesh.VertexFace;
        var pos = mesh.Positions;
        if (vf.Length == 0 || pos.Length < 3) return picked;
        var cam = renderer.Camera;
        var vp = cam.ViewProj();
        var inside = new bool[faces.Count];
        var count = Math.Min(vf.Length, pos.Length / 3);
        for (var v = 0; v < count; v++)
        {
            var f = (int)vf[v];
            if (f < 0 || f >= faces.Count || inside[f]) continue;
            var o = v * 3;
            var (px, py, _) = cam.Project(new Vec3(pos[o], pos[o + 1], pos[o + 2]), vp);
            if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
            if (px < x1 || px > x2 || py < y1 || py > y2) continue;
            inside[f] = true;
        }
        for (var i = 0; i < faces.Count; i++)
            if (inside[i]) picked.Add(SelItem.Face(i, faces[i].Name));
        return picked;
    }

    private void DefaultClick(SelItem? hit, VPEvent ev)
    {
        if (Clicked != null)
        {
            Clicked(hit, ev);
            return;
        }
        if (hit == null) { if (!ev.Shift && !ev.Ctrl) session.Selection.Clear(); return; }
        if (ev.Shift || ev.Ctrl) session.Selection.Toggle(hit);
        else session.Selection.Set(new List<SelItem> { hit });
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Capture lost without a mouse up (window switch, OS gesture): end the gesture.
        if (!Capture && annotationDrag is { Placing: false })
            EndAnnotationDrag(cancelled: true);
        if (!Capture && kind != GestureKind.None)
        {
            var s = ChromeStyle.Scale(this);
            EndGesture(pointer.X / s, pointer.Y / s, gbutton, pointer, cancelled: true);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        pointerIn = false;
        OverlayLeave?.Invoke();
        if (annotationDrag == null) ClearAnnotationHover();
        if (kind == GestureKind.None)
            session.Selection.SetHover(null);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (annotationDrag != null) return;
        var wProf = WheelProf();
        var swAll = wProf ? System.Diagnostics.Stopwatch.StartNew() : null;
        var t0 = wProf ? swAll!.ElapsedTicks : 0;
        BeginInteraction();
        RestartSettle(SETTLE_WHEEL_MS);
        var s = ChromeStyle.Scale(this);
        var x = e.X / s;
        var y = e.Y / s;
        if ((ModifierKeys & Keys.Shift) != 0 && (ModifierKeys & Keys.Control) == 0)
        {
            renderer.Camera.Pan(0, -(-e.Delta));
            return;
        }
        var now = Environment.TickCount64;
        var pick = -1.0;
        if (now - wheelT > 250 || Math.Abs(x - wheelX) > DRAG_PX || Math.Abs(y - wheelY) > DRAG_PX)
        {
            var sp = wProf ? System.Diagnostics.Stopwatch.StartNew() : null;
            FocusZoomAt(x, y);
            pick = sp is null ? -1 : sp.Elapsed.TotalMilliseconds;
            wheelX = x; wheelY = y;
        }
        wheelT = now;
        var dy = -(double)e.Delta;
        if (InvertZoom && (ModifierKeys & Keys.Control) == 0) dy = -dy;
        var k = (ModifierKeys & Keys.Control) != 0 ? 0.01 : 0.0012;
        // Anchored once per burst: the zoom then keeps pulling towards the point where the spin
        // started, so a fast spin does not chase the cursor across the model.
        if (Math.Abs(wheelTarget - wheelShown) < 1e-6)
        {
            wheelX = x;
            wheelY = y;
        }
        wheelTarget = Math.Clamp(wheelTarget + dy * k, -0.9, 0.9);
        wheelFrameT = 0;
        // The frames this still owes are drawn by Tick, which keeps running while it is non-zero.
        if (!loop.Enabled) loop.Start();
        if (wProf)
        {
            var ms = (swAll!.ElapsedTicks - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            WheelProfLine($"wheel delta={e.Delta} pick={pick:F2} handler={ms:F2} remaining={wheelTarget - wheelShown:F4}");
        }
    }

    /// <summary>
    /// Moves the camera one frame closer to the wheel target. An exponential approach spreads a notch
    /// over a few continuous frames and lets a burst catch up quickly, while the per-frame step stays
    /// capped so a big number of notches never lands in one visible jump.
    /// </summary>
    private void PumpWheelZoom()
    {
        var remaining = wheelTarget - wheelShown;
        if (Math.Abs(remaining) < 2e-4)
        {
            wheelShown = wheelTarget;
            wheelFrameT = 0;
            return;
        }
        var now = (long)NowMs();
        var dt = wheelFrameT > 0 ? Math.Clamp(now - wheelFrameT, 1, 60) : 16.0;
        wheelFrameT = now;
        var step = Math.Clamp(remaining * (1 - Math.Exp(-dt / WheelTauMs)), -0.12, 0.12);
        if (Math.Abs(step) < 1e-6)
        {
            wheelShown = wheelTarget;
            wheelFrameT = 0;
            return;
        }
        wheelShown += step;
        renderer.Camera.ZoomAt(Math.Exp(step), wheelX, wheelY);
        RestartSettle(SETTLE_WHEEL_MS);
        if (!loop.Enabled) loop.Start();
    }

    private static readonly string? wheelProfPath = Environment.GetEnvironmentVariable("BK3D_PROF");
    private static bool WheelProf() => wheelProfPath is not null;

    private static void WheelProfLine(string line)
    {
        try { System.IO.File.AppendAllText(wheelProfPath + ".wheel", line + Environment.NewLine); } catch { }
    }

    private void FocusZoomAt(double x, double y)
    {
        var cam = renderer.Camera;
        if (cam.Ortho || cam.Animating) return;
        var p = renderer.Pick(x, y, new PickWant(Face: true, Edge: false, Vertex: false), 0)?.Point;
        if (p is Vec3 pt) cam.FocusDepth(pt);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (annotationDrag != null && e.KeyCode == Keys.Escape)
        {
            EndAnnotationDrag(cancelled: true);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
        var cam = renderer.Camera;
        var step = e.Shift ? Math.PI / 2 : Math.PI / 12;
        var ctrl = e.Control;
        var handled = true;
        if (ctrl && e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            const double d = 40;
            if (e.KeyCode == Keys.Left) cam.Pan(d, 0);
            else if (e.KeyCode == Keys.Right) cam.Pan(-d, 0);
            else if (e.KeyCode == Keys.Up) cam.Pan(0, d);
            else cam.Pan(0, -d);
        }
        else if (e.Alt && e.KeyCode == Keys.Left) RotateView("back", step);
        else if (e.Alt && e.KeyCode == Keys.Right) RotateView("back", -step);
        else if (e.KeyCode == Keys.Left) RotateView("up", -step);
        else if (e.KeyCode == Keys.Right) RotateView("up", step);
        else if (e.KeyCode == Keys.Up) RotateView("right", -step);
        else if (e.KeyCode == Keys.Down) RotateView("right", step);
        else if (!ctrl && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add)) ZoomBy(0.8);
        else if (!ctrl && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract)) ZoomBy(1.25);
        else if (!ctrl && !e.Alt && e.KeyCode == Keys.F) ZoomToFit();
        else handled = false;
        if (!handled) return;
        BeginInteraction();
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    // With a pump this runs on the render thread, before the frame the new camera belongs to is drawn:
    // the origin marker has to be resized in that same frame or it visibly lags the zoom. It therefore
    // reads only the camera and originSel, never the selection set the UI thread is mutating. What the
    // workspace listens for (adaptive meshing) and the view's own timers stay on the UI thread.
    private void OnCameraMoved()
    {
        var px = renderer.Camera.PixelSize;
        if (Math.Abs(px - originPx) > 1e-12) DrawOrigin();
        Post(cameraWork);
    }

    private void HostCameraWork()
    {
        CameraMoved?.Invoke();
        if (pointerIn)
        {
            rehover.Stop();
            rehover.Start();
        }
    }

    // ---- painting ----

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SyncSize();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        SyncSize();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) SyncSize();
    }

    private void SyncSize()
    {
        if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
        var s = ChromeStyle.Scale(this);
        var dpr = s * DeviceDpi / 96.0;
        renderer.Resize(ClientSize.Width / s, ClientSize.Height / s, dpr);
        ApplyPendingFit();
        CameraMoved?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // The pump's buffer, not the live one: the raster arrays belong to the render thread while it
        // is drawing, and this has to return before the next input message.
        var pumped = renderer.PumpActive;
        if (!pumped && renderer.Dirty) renderer.Frame(NowMs());
        var w = pumped ? renderer.PublishedWidth : renderer.Width;
        var h = pumped ? renderer.PublishedHeight : renderer.Height;
        if (w < 1 || h < 1)
        {
            e.Graphics.Clear(BackColor);
            renderer.RequestRender();
            return;
        }
        if (buffer == null || bufW != w || bufH != h)
        {
            buffer = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32, null);
            bufW = w;
            bufH = h;
        }
        var bmp = buffer;
        bmp.Lock();
        try
        {
            var stride = bmp.BackBufferStride / 4;
            var ok = false;
            unsafe
            {
                var dst = new Span<uint>((uint*)bmp.BackBuffer, (bufH - 1) * stride + bufW);
                ok = renderer.CopyPublished(dst, stride);
            }
            if (!ok)
            {
                renderer.RequestRender();
            }
            else
            {
                bmp.AddDirtyRect(new System.Windows.Int32Rect(0, 0, w, h));
            }
        }
        finally
        {
            bmp.Unlock();
        }
        // The renderer's frame is in device pixels; stretch it over the whole client area
        // (CSS/DIP rect), which maps 1:1 at full resolution.
        var cssW = ClientSize.Width;
        var cssH = ClientSize.Height;
        e.Graphics.DrawImage(bmp, new RectangleF(0, 0, cssW, cssH));
        var hasPmi = ShowPmi && pmiWorldModel is { Texts.Count: > 0 };
        var doc = session.Store.Doc;
        var hasAnnotations = doc.MeasureAnnotations is { Count: > 0 }
            || (doc.EnvelopeBox && session.Bbox != null);
        if (PaintOverlay != null || hasPmi || hasAnnotations || rubber != null)
        {
            var s = ChromeStyle.Scale(this);
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.ScaleTransform(s, s);
            var overlayW = (float)(cssW / s);
            var overlayH = (float)(cssH / s);
            if (hasPmi) PaintPmiLabels(e.Graphics, overlayW, overlayH);
            if (hasAnnotations) PaintMeasureAnnotations(e.Graphics, overlayW, overlayH);
            if (rubber != null) PaintRubber(e.Graphics);
            PaintOverlay?.Invoke(e.Graphics, overlayW, overlayH);
            e.Graphics.Restore(state);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loop.Stop();
            rehover.Stop();
            settle.Stop();
            LogInteraction();
            selectionOff?.Invoke();
            selectionOff = null;
            loop.Dispose();
            rehover.Dispose();
            settle.Dispose();
            buffer = null;
            renderer.Dispose();
        }
        base.Dispose(disposing);
    }
}

