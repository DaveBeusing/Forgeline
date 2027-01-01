namespace ForgeLine.Presentation;

/// <summary>Physical client-pixel geometry. Regions never include letterbox space.</summary>
public readonly record struct FrontendRegion(float X, float Y, float Width, float Height, bool Interactive = false)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool Contains(float x, float y) => Interactive && Width > 0 && Height > 0 &&
        x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>Passive layout contract shared by frontend composition and input; HUD layout is independent.</summary>
public readonly record struct FrontendGeometry
{
    public const int MaximumMenuRows = 8;
    public float Width { get; init; }
    public float Height { get; init; }
    public float Scale { get; init; }
    public float Dpi { get; init; }
    public float UserScale { get; init; }
    public FrontendRegion Background => new(0, 0, Width, Height);
    public FrontendRegion SafeArea { get; init; }
    public FrontendRegion Header { get; init; }
    public FrontendRegion Title { get; init; }
    public FrontendRegion Navigation { get; init; }
    public FrontendRegion Details { get; init; }
    public FrontendRegion PrimaryAction { get; init; }
    public FrontendRegion SecondaryAction { get; init; }
    public FrontendRegion Footer { get; init; }
    public FrontendRegion Feedback { get; init; }
    public FrontendRegion Decorative { get; init; }
    public FrontendRegion MenuArtwork { get; init; }
    /// <summary>True for the pages with a picture in the middle and an explanation on the right: a new match and the units.</summary>
    public bool Order { get; init; }
    /// <summary>The place for the picture of a map beside the rows, with room for two lines of explanation below. Empty if the window is too narrow.</summary>
    public FrontendRegion MapPreview
    {
        get
        {
            float side = MathF.Floor(MathF.Min(Order ? (Decorative.Width - 28 * Scale) * .55f : Decorative.Width, PrimaryAction.Bottom - Title.Y - 56 * Scale));
            return side < 140 ? default : new(Decorative.X, Title.Y, side, side);
        }
    }
    /// <summary>The panel that explains a page. Empty if the window is too narrow.</summary>
    public FrontendRegion Info
    {
        get
        {
            float left = Order && MapPreview.Width > 0 ? MapPreview.Right + 28 * Scale : Decorative.X;
            float width = MathF.Floor(MathF.Min(Decorative.Right - left, 640 * Scale));
            return width < 240 * Scale ? default : new(left, Title.Y, width, PrimaryAction.Bottom - Title.Y);
        }
    }
    /// <summary>The panel in the lower right corner of the main menu.</summary>
    public FrontendRegion MenuInfo
    {
        get
        {
            float width = MathF.Min(MenuArtwork.Width, 460 * Scale), height = MathF.Min(MenuArtwork.Height, 236 * Scale);
            return width < 300 * Scale || height < 200 * Scale ? default : Rect(MenuArtwork.Right - width, Navigation.Bottom - height, width, height);
        }
    }
    /// <summary>The place for the model of a unit: beside the rows, or at the top of the panel if the window has no room for both.</summary>
    public FrontendRegion Model => Order ? MapPreview : Info.Width <= 0 ? default : Rect(Info.X + 16 * Scale, Info.Y + 52 * Scale, Info.Width - 32 * Scale, Info.Height * .34f);
    public float MenuStride { get; init; }
    public float DetailStride { get; init; }
    public bool Controls { get; init; }
    public int VisibleDetailRows { get; init; }
    public bool IsEmpty => Scale <= 0;
    public FrontendRegion PauseBackdrop
    {
        get
        {
            float top = MathF.Min(Header.Y, Title.Y);
            return new(Navigation.X, top, Navigation.Width, MathF.Max(0, Footer.Bottom - top));
        }
    }

    /// <summary>Visual sheet behind the navigation or detail column. It runs over the full viewport height.</summary>
    public FrontendRegion Sheet(bool navigation)
    {
        float right = MathF.Min(Width, (navigation ? Navigation.Right : Details.Right) + 40 * Scale);
        // A sliver of artwork beside a wide table would read as a rendering fault.
        if (Width - right < 160 * Scale) right = Width;
        return new(0, 0, MathF.Round(right), Height);
    }

    private static FrontendRegion Rect(float x, float y, float width, float height, bool interactive = false) =>
        new(MathF.Round(x), MathF.Round(y), MathF.Max(0, MathF.Round(width)), MathF.Max(0, MathF.Round(height)), interactive);

    public FrontendRegion MenuRow(int index) => index is >= 0 and < MaximumMenuRows && !IsEmpty
        ? Rect(Navigation.X, Navigation.Y + index * MenuStride * Scale, Navigation.Width, 52 * Scale, true) : default;
    public FrontendRegion DetailRow(int index) => index >= 0 && index < VisibleDetailRows && !IsEmpty
        ? Rect(Details.X, Details.Y + index * DetailStride * Scale, Details.Width, (DetailStride - 10) * Scale, true) : default;
    public FrontendRegion SettingsTab(int index) => index is >= 0 and < 4 && !IsEmpty
        ? Rect(Details.X + index * Details.Width / 4, Details.Y - 54 * Scale, Details.Width / 4 - 4 * Scale, 42 * Scale, true) : default;
    public FrontendRegion DetailLabel(int index) { var r = DetailRow(index); return Rect(r.X + 20 * Scale, r.Y + 13 * Scale, r.Width * .34f - 40 * Scale, 28 * Scale); }
    public FrontendRegion DetailValue(int index, bool adjustable)
    {
        var r = DetailRow(index); float left = r.X + r.Width * .36f;
        return Rect(left, r.Y + 13 * Scale, (adjustable ? Decrease(index).X : r.Right - 20 * Scale) - left - 12 * Scale, 28 * Scale);
    }
    public FrontendRegion Decrease(int index) { var r = DetailRow(index); return r.Width > 0 ? Rect(r.Right - 106 * Scale, r.Y + (r.Height - 36 * Scale) * .5f, 46 * Scale, 36 * Scale, true) : default; }
    public FrontendRegion Increase(int index) { var r = DetailRow(index); return r.Width > 0 ? Rect(r.Right - 54 * Scale, r.Y + (r.Height - 36 * Scale) * .5f, 46 * Scale, 36 * Scale, true) : default; }

    /// <summary>Square beside the logo and above the settings. Nothing else is drawn there in any layout.</summary>
    public FrontendRegion HdrCalibration
    {
        get
        {
            float top = SafeArea.Y + 16 * Scale, size = MathF.Min(230 * Scale, Title.Y - 16 * Scale - top);
            return IsEmpty || size <= 0 ? default : Rect(Details.Right - size, top, size, size);
        }
    }

    public static FrontendGeometry Resolve(float width, float height, float userScale = 1, float dpi = 96, bool controls = false, bool order = false)
    {
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return default;
        if (!float.IsFinite(userScale) || userScale <= 0) throw new ArgumentOutOfRangeException(nameof(userScale));
        if (!float.IsFinite(dpi) || dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));
        float viewport = MathF.Min(width / 1920, height / 1080);
        // Retain a readable minimum at supported sizes; compact header/art before shrinking commands.
        float scale = MathF.Min(MathF.Max(viewport * userScale * dpi / 96, MathF.Min(.75f, viewport)),
            MathF.Min(3, MathF.Min(height / 850, width / 1100)));
        float left = 82 * viewport;
        float right = width - 82 * viewport;
        float menuStride = height / scale >= 1060 ? 72 : height / scale >= 940 ? 64 : 56;
        float menuHeight = ((MaximumMenuRows - 1) * menuStride + 52) * scale;
        float menuY = MathF.Min(338 * scale, height - 190 * scale - menuHeight);
        float detailY = MathF.Min(377 * scale, height * .35f);
        float actionY = height - 242 * scale;
        float detailWidth = controls ? right - left - 10 * scale : MathF.Min(right - left - 10 * scale, MathF.Max(980 * viewport, 950 * scale));
        // Without room for a readable map beside them the rows keep their usual width.
        if (order && right - left >= 1250 * scale) detailWidth = MathF.Min(680 * scale, (right - left) * .47f);
        else order = false;
        float stride = controls ? 52 : 58;
        int rows = Math.Clamp((int)((actionY - detailY - 6 * scale) / (stride * scale)), 1, 7);
        var result = new FrontendGeometry { Width = width, Height = height, Scale = scale, Dpi = dpi, UserScale = userScale };
        return result with
        {
            SafeArea = Rect(left, 24 * scale, right - left, height - 48 * scale),
            Header = Rect(left + 12 * scale, MathF.Min(80 * scale, menuY - 170 * scale), right - left, 90 * scale),
            Title = Rect(left + 12 * scale, MathF.Min(menuY - 52 * scale, detailY - 91 * scale), detailWidth - 24 * scale, 35 * scale),
            Navigation = Rect(left, menuY, MathF.Min(560 * scale, right - left), menuHeight),
            Details = Rect(left + 10 * scale, detailY, detailWidth, rows * stride * scale - 10 * scale),
            PrimaryAction = Rect(left + 10 * scale + detailWidth - 290 * scale, actionY, 290 * scale, 58 * scale, true),
            SecondaryAction = Rect(left + 10 * scale, actionY, 220 * scale, 58 * scale, true),
            Footer = Rect(left + 12 * scale, height - 150 * scale, right - left - 24 * scale, 70 * scale, true),
            Feedback = Rect(left + 12 * scale, height - 175 * scale, right - left - 24 * scale, 28 * scale),
            Decorative = Rect(left + detailWidth + 50 * scale, detailY, MathF.Max(0, right - left - detailWidth - 50 * scale), actionY - detailY),
            MenuArtwork = Rect(left + MathF.Min(560 * scale, right - left) + 40 * scale, MathF.Max(190 * scale, menuY - 90 * scale),
                MathF.Max(0, right - left - MathF.Min(560 * scale, right - left) - 40 * scale), height - 210 * scale - MathF.Max(190 * scale, menuY - 90 * scale)),
            MenuStride = menuStride, DetailStride = stride, Controls = controls, Order = order, VisibleDetailRows = rows
        };
    }
}
