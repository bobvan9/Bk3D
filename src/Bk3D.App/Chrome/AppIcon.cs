using System.Drawing.Imaging;

namespace Bk3D.App.Chrome;

internal static class AppIcon
{
    private const string IconResource = "Bk3D.App.Resources.bk3d.ico";
    private const float ViewBoxWidth = 1072f;
    private const float ViewBoxHeight = 1024f;
    internal static readonly Color TrayDarkPurple = Color.FromArgb(0x6D, 0x28, 0xD9);
    internal static readonly Color TrayLightPurple = Color.FromArgb(0xA7, 0x8B, 0xFA);
    private static readonly IconLayer[] Layers =
    {
        CreateLayer("M546.352572 455.401c130.619594-117.358507 267.202441-246.505824 267.202441-316.952703S748.255808 9.290387 671.072465 9.290387c-53.42566 0-94.977774 23.471701-124.677525 58.689846", 0x21, 0x92, 0x1F),
        CreateLayer("M546.352572 464.658341a9.257341 9.257341 0 0 1-6.185683-16.142091c92.308609-82.945349 264.120192-237.259075 264.130784-310.067953 0-31.362684-13.928379-61.231907-39.190115-84.121053a139.696872 139.696872 0 0 0-93.982133-35.779516c-46.360847 0-87.012647 19.150197-117.570345 55.406349a9.260518 9.260518 0 0 1-14.161401-11.937097C573.510263 21.460507 619.066123 0.086006 671.051281 0.086006a158.169186 158.169186 0 0 1 106.417051 40.503514c29.244299 26.479807 45.354614 61.200131 45.344022 97.858777 0 34.296647-28.460497 82.405161-87.012647 147.090034-51.466154 56.889218-118.513026 118.565986-183.261452 176.747419a9.236157 9.236157 0 0 1-6.185683 2.372591z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M546.39494 67.980233c-23.747091-35.228736-65.320389-58.721621-118.735457-58.721621-77.172751 0-142.49314 58.689845-142.503732 129.126133s130.661962 193.736864 261.196821 317.016255", 0x90, 0xD6, 0x65),
        CreateLayer("M546.352572 464.658341a9.214973 9.214973 0 0 1-6.355154-2.53147l-0.529596-0.49782c-135.576614-128.003389-263.580004-248.91019-263.569412-323.244306 0-36.669237 16.120907-71.421337 45.365206-97.869369A157.999715 157.999715 0 0 1 427.542972 0.001271h0.116511c53.436252 0 99.511117 22.899738 126.404009 62.810103a9.257341 9.257341 0 1 1-15.347696 10.358901c-23.397558-34.730916-63.879888-54.654323-111.066905-54.654323h-0.105919a139.548585 139.548585 0 0 0-93.865622 35.737149c-25.357064 22.889146-39.253667 52.811328-39.264258 84.131644 0 29.19134 25.876068 72.469937 79.111072 132.314302 48.595743 54.654323 114.721118 117.051341 178.653966 177.425302l0.529596 0.497821a9.257341 9.257341 0 0 1-6.355154 15.993803z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M579.018063 496.582397c123.406495 118.629538 264.490909 243.285879 341.239983 243.688372 82.616999 0.391901 142.027095-58.350904 142.313077-129.22146 0.22243-47.229385-23.196311-88.675579-64.441259-112.486223", 0x21, 0x92, 0x1F),
        CreateLayer("M921.073624 749.52811h-0.857946c-37.07173-0.190655-88.972153-26.16205-158.698782-79.439423-66.940953-51.106028-139.876935-119.68873-188.917539-166.875746a9.2584 9.2584 0 0 1 12.837411-13.345823c48.712254 46.890443 121.139823 115.017692 187.318158 165.551756 65.468676 49.993877 115.113019 75.425084 147.556079 75.594555h0.762619c36.722197 0 70.39392-12.551429 94.914222-35.398207 23.937746-22.30659 37.198834-52.334692 37.325936-84.565913 0.211838-44.306014-21.586339-82.362793-59.812589-104.436361a9.257341 9.257341 0 0 1 9.257341-16.036171 135.841412 135.841412 0 0 1 69.06993 120.546675c-0.148287 37.40008-15.495983 72.215731-43.215046 98.038839-27.962677 26.056131-66.125375 40.365819-107.539794 40.365819z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M998.161639 498.594862c41.435603-23.40815 65.246246-64.61073 65.479268-111.861299 0.338942-70.838781-58.414455-130.185326-141.052638-130.556042-76.749074-0.370717-213.035347 117.040749-343.570206 240.436652", 0x90, 0xD6, 0x65),
        CreateLayer("M998.172231 507.852203a9.257341 9.257341 0 0 1-4.554527-17.360162c38.406313-21.70285 60.564616-59.547791 60.776455-103.800845a115.515512 115.515512 0 0 0-36.531543-84.947223c-24.45675-23.249271-58.255576-36.139641-95.327307-36.309112h-0.328349c-75.456859 0-219.623523 127.103076-336.823152 237.873407a9.257341 9.257341 0 1 1-12.710307-13.451742c105.813311-99.987753 160.690064-143.414637 192.762406-167.299424 68.24376-50.883598 119.551035-75.67929 156.792236-75.67929h0.423677c41.732177 0.190655 80.08553 14.892244 107.974063 41.403827 27.454264 26.087906 42.473611 61.051844 42.293549 98.504884a135.809637 135.809637 0 0 1-70.182082 119.868793 9.204381 9.204381 0 0 1-4.565119 1.196887z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M547.750706 530.116425C429.068209 653.52292 304.475418 794.607334 304.083517 871.356408c-0.391901 82.616999 58.350904 142.027095 129.221461 142.313078 47.239977 0.22243 88.675579-23.196311 112.486222-64.44126", 0x21, 0x92, 0x1F),
        CreateLayer("M433.908717 1022.926826H433.209651c-37.389488-0.148287-72.205139-15.506575-98.03884-43.215045-26.225601-28.153331-40.567065-66.644379-40.365818-108.39774 0.201247-37.07173 26.172642-88.972153 79.439422-158.698783 51.11662-66.940953 119.68873-139.876935 166.875747-188.917538a9.2584 9.2584 0 0 1 13.345823 12.83741c-46.837483 48.722846-114.964732 121.129231-165.509389 187.318159-50.025652 65.468676-75.467451 115.113019-75.636922 147.556079-0.169471 37.008179 12.39255 70.965884 35.398207 95.67684 22.30659 23.937746 52.345283 37.198834 84.576505 37.325937h0.624923c44.030624 0 81.843789-21.776994 103.800846-59.812589a9.257341 9.257341 0 1 1 16.025579 9.257341 135.777861 135.777861 0 0 1-119.847608 69.069929z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M545.73824 949.260002c23.40815 41.435603 64.61073 65.246246 111.861299 65.479268 70.838781 0.338942 130.185326-58.414455 130.556043-141.052639 0.370717-76.749074-117.040749-213.045939-240.436652-343.570206", 0x90, 0xD6, 0x65),
        CreateLayer("M658.224463 1023.996611h-0.667291a135.841412 135.841412 0 0 1-119.879385-70.182082 9.257341 9.257341 0 0 1 16.120907-9.109054c21.70285 38.406313 59.547791 60.564616 103.800845 60.776454a115.451961 115.451961 0 0 0 84.98959-36.531542c23.238679-24.45675 36.139641-58.308536 36.29852-95.327307 0.360125-75.382716-126.933605-219.782402-237.873406-337.172685a9.257341 9.257341 0 0 1 13.462334-12.710308c100.019529 105.834495 143.37227 160.711248 167.288832 192.772999 51.074253 68.497966 75.816985 119.91116 75.636922 157.194729-0.180063 41.732177-14.828692 80.08553-41.393235 107.974063-25.929027 27.305977-60.638759 42.314732-97.784633 42.314733z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M501.421635 493.256533c-122.135464 120.038263-261.948848 246.26221-344.724726 247.575608-76.802034 1.218071-142.726162-56.772707-143.891274-127.611488-0.752027-47.208201 28.132147-88.972153 63.202004-113.174697", 0x90, 0xD6, 0x65),
        CreateLayer("M154.28195 750.110666a156.506254 156.506254 0 0 1-104.023275-39.126564C20.749577 684.875012 4.173218 650.207648 3.58007 613.358348c-0.857946-54.431892 34.14836-98.165942 67.205751-120.949169a9.257341 9.257341 0 1 1 10.507188 15.241777c-29.106604 20.061102-59.950284 58.255576-59.198258 105.410818 1.059192 64.695466 61.35901 118.523618 132.229567 118.523618h2.224304c80.244409-1.271031 222.991755-131.562276 338.380164-244.927627a9.257341 9.257341 0 0 1 12.975106 13.208128c-125.164754 122.972226-264.798075 248.91019-351.058696 250.234181z", 0xFF, 0xFF, 0xFF),
        CreateLayer("M76.050007 500.024772c-35.821884-23.058616-66.030048-63.901071-66.729115-111.119864-1.122744-70.838781 62.916023-130.905576 139.728648-132.187199 82.669959-1.366358 214.528808 114.625791 352.393279 236.401129", 0x21, 0x92, 0x1F),
        CreateLayer("M76.039415 509.239745a9.236157 9.236157 0 0 1-4.978204-1.472277C37.294161 486.032842 0.900313 443.432127 0.095327 389.000235c-0.656699-36.828116 14.828692-72.014484 43.426885-99.055664a156.76046 156.76046 0 0 1 105.283714-42.526571h1.535829c86.853769 0 218.193614 116.002741 357.180827 238.77372a9.257341 9.257341 0 0 1-12.212487 13.833052c-131.011496-115.684983-266.429231-235.320753-346.154635-234.081498-71.845014 1.186295-131.657603 57.408223-130.619595 122.770979 0.741435 47.112873 32.834961 84.343483 62.492346 103.483088a9.257341 9.257341 0 0 1-4.988796 17.042404z", 0xFF, 0xFF, 0xFF),
    };
    private static readonly IconLayer[] TrayLayers = BuildTrayLayers();
    private static Icon? _small;
    private static Icon? _traySmall;

    public static Icon? Small
    {
        get
        {
            if (_small != null) return _small;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(IconResource);
                if (s != null) _small = new Icon(s, new Size(48, 48));
            }
            catch (Exception ex)
            {
                AppLog.Warn("App icon resource could not be loaded.", ex);
            }
            return _small;
        }
    }

    /// <summary>Purple variant of the clover used only in the notification area.</summary>
    public static Icon? TraySmall
    {
        get
        {
            if (_traySmall != null) return _traySmall;
            try
            {
                using var s = typeof(AppIcon).Assembly.GetManifestResourceStream(IconResource);
                if (s != null) _traySmall = CreateTrayIcon(s);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Tray icon resource could not be loaded.", ex);
            }
            return _traySmall;
        }
    }

    private static Icon CreateTrayIcon(Stream stream)
    {
        using var sourceIcon = new Icon(stream, new Size(48, 48));
        using var source = sourceIcon.ToBitmap();
        using var recolored = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
                recolored.SetPixel(x, y, RecolorTrayPixel(source.GetPixel(x, y)));
        }
        return Icon.FromHandle(recolored.GetHicon());
    }

    private static Color RecolorTrayPixel(Color c)
    {
        if (c.A == 0 || c.G <= c.R || c.G <= c.B) return c;
        var dark = MapGreenToPurple(c, 0x21, 0x92, 0x1F, TrayDarkPurple, out var darkError);
        var light = MapGreenToPurple(c, 0x90, 0xD6, 0x65, TrayLightPurple, out var lightError);
        return darkError <= lightError ? dark : light;
    }

    private static Color MapGreenToPurple(Color c, int baseR, int baseG, int baseB, Color target, out double error)
    {
        double dr = baseR - 255.0, dg = baseG - 255.0, db = baseB - 255.0;
        double pr = c.R - 255.0, pg = c.G - 255.0, pb = c.B - 255.0;
        var t = Math.Clamp((pr * dr + pg * dg + pb * db) / (dr * dr + dg * dg + db * db), 0.0, 1.0);
        var er = pr - t * dr;
        var eg = pg - t * dg;
        var eb = pb - t * db;
        error = er * er + eg * eg + eb * eb;
        return Color.FromArgb(c.A,
            (int)Math.Round(255.0 + t * (target.R - 255.0)),
            (int)Math.Round(255.0 + t * (target.G - 255.0)),
            (int)Math.Round(255.0 + t * (target.B - 255.0)));
    }

    /// <summary>Draws the clover mark in the brand purple (petals keep the light/dark contrast).</summary>
    public static void Draw(UiGraphics g, RectangleF box)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        var k = Math.Min(box.Width / ViewBoxWidth, box.Height / ViewBoxHeight);
        if (k <= 0) return;
        var x = box.X + (box.Width - ViewBoxWidth * k) / 2f;
        var y = box.Y + (box.Height - ViewBoxHeight * k) / 2f;
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(k, k);
        foreach (var layer in TrayLayers) g.Context.DrawGeometry(layer.Brush, null, layer.Geometry);
        g.Restore(state);
    }

    /// <summary>Green petal -> brand purple: the lighter green takes the lavender, the darker one the deep violet.</summary>
    private static IconLayer[] BuildTrayLayers() =>
        Layers.Select(layer =>
        {
            if (layer.Brush is not System.Windows.Media.SolidColorBrush brush) return layer;
            var c = brush.Color;
            if (c.G <= c.R || c.G <= c.B) return layer;
            var light = c.R + c.G + c.B > 380;
            var target = light ? TrayLightPurple : TrayDarkPurple;
            return new IconLayer(layer.Geometry, CreateBrush(target.R, target.G, target.B));
        }).ToArray();

    private static IconLayer CreateLayer(string path, byte r, byte g, byte b)
    {
        var geometry = System.Windows.Media.Geometry.Parse("F1 " + path);
        geometry.Freeze();
        return new IconLayer(geometry, CreateBrush(r, g, b));
    }

    private static System.Windows.Media.Brush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private sealed record IconLayer(System.Windows.Media.Geometry Geometry, System.Windows.Media.Brush Brush);
}
