using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Shared atlas residency (deduplicated by group) and bounded per-owner recording costs.</summary>
public readonly record struct GameplayHudSkinDiagnostics(long CoreBytes, long IconBytes, long PortraitBytes,
    int Batches, int Buffers, int Draws, int Vertices, long VertexUploadBytes, int MissingAssets, int DroppedQuads)
{
    public long ResidentPageBytes => CoreBytes + IconBytes + PortraitBytes;
    public bool Prepared => CoreBytes > 0;
    internal GameplayHudSkinDiagnostics Combine(GameplayHudSkinDiagnostics other) => new(
        Math.Max(CoreBytes, other.CoreBytes), Math.Max(IconBytes, other.IconBytes), Math.Max(PortraitBytes, other.PortraitBytes),
        Batches + other.Batches, Buffers + other.Buffers, Draws + other.Draws, Vertices + other.Vertices,
        VertexUploadBytes + other.VertexUploadBytes, MissingAssets + other.MissingAssets, DroppedQuads + other.DroppedQuads);
}

/// <summary>Prepared render-thread resources. Skin precedes the owner's dynamic geometry and live text.
/// Bootstrap/test devices remain independent of assets; a required production asset failure is explicit.</summary>
internal sealed class GameplayHudSkin : IDisposable
{
    private static readonly Dictionary<string, string> PanelIds = new[] { "panel.primary", "panel.resource", "panel.raised", "panel.compact", "panel.inset", "panel.portrait", "panel.tooltip", "panel.minimap", "control.button_compact", "control.tab" }
        .ToDictionary(static role => role, static role => "ui.skin.directorate." + role, StringComparer.Ordinal);
    private readonly UiSkinResources? _core, _icons, _portraits;
    private readonly UiSkinBatch? _panels, _symbols, _marks, _images;
    /// <summary>Military map symbols, simple pictures, or both. Only the map can show both at once.</summary>
    internal MapSymbolMode SymbolMode { get; set; }
    internal GameplayHudSkinDiagnostics Diagnostics
    {
        get
        {
            var core = _panels?.Diagnostics ?? default; var icons = _symbols?.Diagnostics ?? default; var marks = _marks?.Diagnostics ?? default; var portraits = _images?.Diagnostics ?? default;
            return new(Math.Max(core.PageBytes, marks.PageBytes), icons.PageBytes, portraits.PageBytes, (_panels is null ? 0 : 1) + (_symbols is null ? 0 : 1) + (_marks is null ? 0 : 1) + (_images is null ? 0 : 1),
                core.BufferCount + marks.BufferCount + icons.BufferCount + portraits.BufferCount, core.Draws + marks.Draws + icons.Draws + portraits.Draws,
                core.Vertices + marks.Vertices + icons.Vertices + portraits.Vertices, core.VertexUploadBytes + marks.VertexUploadBytes + icons.VertexUploadBytes + portraits.VertexUploadBytes,
                core.MissingAssets + marks.MissingAssets + icons.MissingAssets + portraits.MissingAssets, core.DroppedQuads + marks.DroppedQuads + icons.DroppedQuads + portraits.DroppedQuads);
        }
    }
    internal bool Ready => _panels is not null;
    internal bool MapSymbolsReady => _marks is not null;
    internal int Vertices => (_panels?.Diagnostics.Vertices ?? 0) + (_symbols?.Diagnostics.Vertices ?? 0) + (_marks?.Diagnostics.Vertices ?? 0) + (_images?.Diagnostics.Vertices ?? 0);
    internal GameplayHudSkin(IGraphicsDevice graphics, RuntimeAssetCatalog? catalog, bool icons = false, bool portraits = false, int maximumIcons = 256, bool panels = true, bool mapSymbols = false, bool plans = false)
    {
        if (catalog is null || !graphics.SupportsUiText) return;
        try
        {
            if (panels)
            {
            _core = new(graphics, catalog);
            foreach (string role in new[] { "panel.primary", "panel.resource", "panel.raised", "panel.compact", "panel.inset", "panel.portrait", "panel.tooltip", "panel.minimap",
                "control.button_compact", "control.tab", "control.slider_thumb", "progress.progress_track", "progress.progress_fill",
                "overlay.hover", "overlay.pressed", "overlay.focus", "overlay.selected", "overlay.disabled", "overlay.warning", "overlay.error", "overlay.pending", "overlay.accepted" })
                _ = _core.Sprite("ui.skin.directorate." + role);
            _panels = new(graphics, _core, maximumQuads: 1024);
            }
            if (icons)
            {
                _icons = new(graphics, catalog, UiSkinGroup.Icons);
                foreach (string id in GameplayHudArtwork.RequiredIcons) _ = _icons.Sprite(id);
                _ = _icons.Sprite("ui.artwork.directorate.world.selection_corner.p32");
                foreach (string id in new[] { "ui.artwork.directorate.world.target.p32", "ui.artwork.directorate.world.move.p32",
                    "ui.artwork.directorate.world.attack_move.p32", "ui.artwork.directorate.status.invalid.p32" }) _ = _icons.Sprite(id);
                foreach (string id in OrderSigns.RequiredSprites) _ = _icons.Sprite(id);
                _symbols = new(graphics, _icons, maximumQuads: maximumIcons);
            }
            if (mapSymbols)
            {
                // Map symbols share the page of the panels, so they cost no memory of their own.
                _core ??= new(graphics, catalog);
                foreach (string id in MapSymbolCatalog.RequiredSprites) _ = _core.Sprite(id);
                _marks = new(graphics, _core, maximumQuads: Math.Min(UiSkinBatch.MaximumQuads, maximumIcons * 3));
            }
            if (portraits)
            {
                _portraits = new(graphics, catalog, UiSkinGroup.Portraits);
                foreach (string id in plans ? UnitPlans.RequiredSprites : GameplayHudArtwork.RequiredPortraits) _ = _portraits.Sprite(id);
                _images = new(graphics, _portraits, maximumQuads: 64);
            }
        }
        catch
        {
            Dispose();
            throw; // Never advertise a partially prepared production HUD as ready.
        }
    }
    /// <summary>Frames never get thinner than at 1080p, where one line is one pixel.</summary>
    internal void Begin(IGraphicsCommandContext context, float scale = 1)
    {
        _panels?.Begin(context.Width, context.Height, context.FrameIndex, FrameScale(scale));
        _symbols?.Begin(context.Width, context.Height, context.FrameIndex);
        _marks?.Begin(context.Width, context.Height, context.FrameIndex);
        _images?.Begin(context.Width, context.Height, context.FrameIndex);
    }
    internal static float FrameScale(float scale) => float.IsFinite(scale) ? Math.Clamp(scale, 1, 4) : 1;
    internal bool Panel(HudRect r, string role = "panel.primary", float alpha = 1)
    {
        if (_panels is null) return false;
        _panels.Draw(PanelIds[role], Rect(r), new Vector4(1, 1, 1, alpha), true);
        return true;
    }
    internal bool Control(HudRect r, bool enabled = true, bool selected = false, bool hover = false, bool pressed = false, string role = "control.button_compact")
    {
        if (!Panel(r, role)) return false;
        if (!enabled) State(r, UiSkinState.Disabled);
        else
        {
            if (selected) { State(r, UiSkinState.Selected); State(r, UiSkinState.Focus); }
            if (hover) State(r, UiSkinState.Hover);
            if (pressed) State(r, UiSkinState.Pressed);
        }
        return true;
    }
    /// <summary>Rounded, neutral coverage multiplied by an opaque identity color behind a light symbol.</summary>
    internal bool Tile(HudRect r, Vector4 color)
    {
        if (_panels is null) return false;
        _panels.Draw("ui.skin.directorate.control.slider_thumb", Rect(r), color, true);
        return true;
    }
    internal void State(HudRect r, UiSkinState state, float alpha = 1) => _panels?.Overlay(state, Rect(r), new Vector4(1, 1, 1, Math.Clamp(alpha, 0, 1)));
    internal void PanelClip(HudRect r) => _panels?.SetClip(Rect(r));
    internal void IconClip(HudRect r) { _symbols?.SetClip(Rect(r)); _marks?.SetClip(Rect(r)); }
    internal bool Icon(RtsUiIcon icon, float x, float y, float size, Vector4? tint = null)
    {
        if (_symbols is null) return false;
        if (MapSymbolCatalog.IsSymbol(icon))
        {
            // Lists only name own types.
            if (SymbolMode != MapSymbolMode.Pictures)
                return Symbol(x, y, size, MapSide.Own, icon, ForgeLineUiPalette.Own * (tint ?? Vector4.One));
            icon = MapSymbolCatalog.Picture(icon);
        }
        string? id = GameplayHudArtwork.Icon(icon, size);
        if (id is null) return false;
        _symbols.Draw(id, new(x,y,size,size), tint ?? Vector4.One);
        return true;
    }
    /// <summary>The sign of an order or a control. It has no frame.</summary>
    internal void Order(OrderSign sign, float x, float y, float size, Vector4 color)
    {
        if (sign != OrderSign.None) _symbols?.Draw(OrderSigns.Id(sign, size), new(x, y, size, size), color);
    }
    /// <summary>
    /// Frame in the color of the side and a dark sign on it. An old or uncertain report is hollow with a broken frame.
    /// An <paramref name="outline"/> is a light copy of the frame behind it.
    /// </summary>
    internal bool Symbol(float x, float y, float size, MapSide side, RtsUiIcon icon, Vector4 color, bool reported = false, Vector4 outline = default, bool sign = true)
    {
        if (_marks is null) return false;
        var area = new UiSkinRect(x, y, size, size);
        if (outline.W > 0)
        {
            float edge = size * .18f;
            _marks.Draw(MapSymbolCatalog.Frame(side, false, size), new(x - edge, y - edge, size + 2 * edge, size + 2 * edge), outline);
        }
        _marks.Draw(MapSymbolCatalog.Frame(side, reported, size), area, color);
        if (MapSymbolCatalog.IsStructure(icon)) _marks.Draw(MapSymbolCatalog.Structure(size), area, color);
        if (sign && MapSymbolCatalog.IsType(icon))
            _marks.Draw(MapSymbolCatalog.Sign(icon, size), area, reported ? color : ForgeLineUiPalette.TextInverse with { W = color.W });
        return true;
    }
    /// <summary>The sign of a type alone, without a frame.</summary>
    internal void Sign(RtsUiIcon icon, HudRect r, Vector4 color)
    {
        if (MapSymbolCatalog.IsType(icon)) _marks?.Draw(MapSymbolCatalog.Sign(icon, r.Width), Rect(r), color);
    }
    /// <summary>A soldier who is filled from his feet up to the share of his strength.</summary>
    internal void Soldier(HudRect r, float share, Vector4 color, Vector4 empty)
    {
        if (_marks is null) return;
        string id = MapSymbolCatalog.Soldier(r.Width);
        _marks.Draw(id, Rect(r), empty);
        if (share <= 0) return;
        _marks.SetClip(new(r.X, r.Y + r.Height * (1 - share), r.Width, r.Height * share));
        _marks.Draw(id, Rect(r), color);
        _marks.SetClip(new(0, 0, float.MaxValue / 4, float.MaxValue / 4));
    }
    /// <summary>A drawing from above, turned to the left around a pivot that is a share of the field away from its middle.</summary>
    internal void Plan(string id, Vector2 middle, float side, Vector2 pivot, float yaw, Vector4 color)
    {
        if (_images is null) return;
        var (sine, cosine) = MathF.SinCos(float.IsFinite(yaw) ? -yaw : 0);
        Vector2 Corner(float x, float y)
        {
            Vector2 from = new(x - pivot.X, y - pivot.Y);
            return middle + side * (pivot + new Vector2(from.X * cosine - from.Y * sine, from.X * sine + from.Y * cosine));
        }
        _images.DrawProjected(id, Corner(-.5f, -.5f), Corner(.5f, -.5f), Corner(.5f, .5f), Corner(-.5f, .5f), color);
    }
    internal void SymbolPlate(HudRect r, Vector4 color) => _marks?.Draw(MapSymbolCatalog.Plate, Rect(r), color);
    internal void Projected(string id, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 tint) => _symbols?.DrawProjected(id, a, b, c, d, tint);
    internal void Target(HudRect r) => _symbols?.Draw("ui.artwork.directorate.world.target.p32", Rect(r), Vector4.One);
    internal void Order(HudRect r, in RtsCommandMarkerView marker)
    {
        if (marker.State == RtsCommandMarkerState.Pending)
        {
            _panels?.Draw("ui.skin.directorate.overlay.pending", Rect(r), Vector4.One);
            return;
        }
        if (marker.State == RtsCommandMarkerState.Partial)
            _panels?.Draw("ui.skin.directorate.overlay.warning", Rect(r), Vector4.One);
        string id = !marker.Valid ? "ui.artwork.directorate.status.invalid.p32" : marker.Kind switch
        {
            RtsCommandMarkerKind.AttackMove => "ui.artwork.directorate.world.attack_move.p32",
            RtsCommandMarkerKind.Attack => "ui.artwork.directorate.world.target.p32",
            _ => "ui.artwork.directorate.world.move.p32"
        };
        _symbols?.Draw(id, Rect(r), Vector4.One);
    }
    internal bool Portrait(in PlayerSelectionSummary selection, HudRect r)
    {
        if (_images is null) return false;
        string? id = GameplayHudArtwork.Portrait(selection, r.Width);
        if (id is null) return false;
        Panel(r, "panel.portrait");
        _images.Draw(id, Rect(r with { X = r.X + 2, Y = r.Y + 2, Width = r.Width - 4, Height = r.Height - 4 }), Vector4.One);
        return true;
    }
    internal bool Portrait(PlayerSelectionKind kind, uint identity, HudRect r)
    {
        if (_images is null) return false;
        string? id = GameplayHudArtwork.Portrait(kind, identity, r.Width);
        if (id is null) return false;
        Panel(r, "panel.portrait");
        _images.Draw(id, Rect(r with { X = r.X + 1, Y = r.Y + 1, Width = r.Width - 2, Height = r.Height - 2 }), Vector4.One);
        return true;
    }
    internal bool Bar(HudRect r, double fraction, Vector4 tint)
    {
        if (_panels is null) return false;
        // Resample the complete sprite below its authored height: compressed borders would remove the centre.
        bool sliced = r.Height >= 12;
        _panels.Draw("ui.skin.directorate.progress.progress_track", Rect(r), Vector4.One, sliced);
        if (double.IsFinite(fraction))
            _panels.Draw("ui.skin.directorate.progress.progress_fill", Rect(r), tint, sliced, (float)Math.Clamp(fraction,0,1));
        return true;
    }
    /// <summary>A thin line between two parts of a panel.</summary>
    internal bool Rule(HudRect r, Vector4 color)
    {
        _panels?.Draw("ui.skin.directorate.progress.progress_fill", Rect(r), color, false);
        return _panels is not null;
    }
    internal void FlushPanels(IGraphicsCommandContext context) => _panels?.Flush(context);
    internal void FlushArtwork(IGraphicsCommandContext context) { _symbols?.Flush(context); _marks?.Flush(context); _images?.Flush(context); }
    internal void Flush(IGraphicsCommandContext context) { FlushPanels(context); FlushArtwork(context); }
    private static UiSkinRect Rect(HudRect r) => new(r.X,r.Y,r.Width,r.Height);
    public void Dispose()
    {
        _images?.Dispose(); _marks?.Dispose(); _symbols?.Dispose(); _panels?.Dispose();
        _portraits?.Dispose(); _icons?.Dispose(); _core?.Dispose();
    }
}
