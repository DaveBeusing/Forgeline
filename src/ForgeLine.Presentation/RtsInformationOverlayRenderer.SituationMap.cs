using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>The situation map on the whole screen. It uses the symbols, the front line and the ground of the minimap.</summary>
public sealed partial class RtsInformationOverlayRenderer
{
    private const int MaximumCircles = 200;
    private static readonly string[] LayerNames = [.. Enum.GetNames<SituationLayers>().Skip(1).Select(static name => "Map." + name)],
        LayerHelp = [.. LayerNames.Select(static name => name + ".Help")], SideNames = [.. Enumerable.Range(0, 4).Select(static side => "Map.Side" + (MapSide)side), "Map.SideOld"];
    private readonly OverviewSymbols _mapSymbols = new();
    private readonly HashSet<(int, int, int)> _circles = [];
    private readonly List<HudRect> _mapLabels = [];
    private (PresentationSnapshot? Snapshot, CultureInfo? Culture) _situationKey;
    private (IReadOnlyList<SituationReport> Reports, string[] Titles, IReadOnlyList<SituationArrow> Arrows, SituationBalance[] Balance) _situation = ([], [], [], []);

    private void EmitSituationMap(RtsCamera camera, PresentationSnapshot snapshot, in AxisAlignedBounds world, in RtsInformationLayerView view,
        CombatGroupOverviewView groups, in GameplayHudLayout layout, int width, int height)
    {
        var places = SituationMapLayout.Create(layout, world);
        if (places.Map.IsEmpty) return;
        SituationMapView map = view.SituationMap;
        if (_situationKey != (snapshot, CultureInfo.CurrentUICulture))
        {
            _situationKey = (snapshot, CultureInfo.CurrentUICulture);
            IReadOnlyList<SituationReport> list = SituationReport.List(snapshot, world);
            _situation = (list, [.. list.Select(static report => report.Title())], SituationArrow.Group(snapshot.Situation?.Orders ?? []), SituationBalance.Create(snapshot));
        }

        float s = places.Scale;
        // The world behind the map would only disturb. Without the skin the four sides of the map are drawn, because the map comes first.
        HudRect strip = layout.TopStatusBar.IsEmpty ? default : layout.TopStatusBar, hole = places.Map;
        float top = strip.Bottom, edge = 8 * s;
        foreach (HudRect side in (ReadOnlySpan<HudRect>)[new(0, 0, width, strip.Y), new(0, strip.Y, strip.X, strip.Height), new(strip.Right, strip.Y, width - strip.Right, strip.Height)])
            if (!side.IsEmpty) EmitQuad(side, ForgeLineUiPalette.BackgroundDeep, width, height);
        // The edge of the tile stays outside the screen.
        if (!_skin.Tile(new(-edge, top, width + 2 * edge, height - top + edge), ForgeLineUiPalette.BackgroundDeep))
            foreach (HudRect side in (ReadOnlySpan<HudRect>)[new(0, top, width, hole.Y - top), new(0, hole.Bottom, width, height - hole.Bottom),
                new(0, hole.Y, hole.X, hole.Height), new(hole.Right, hole.Y, width - hole.Right, hole.Height)])
                EmitQuad(side, ForgeLineUiPalette.BackgroundDeep, width, height);

        PageHead(places.LayerPanel, "Map.Layers", null);
        PageHead(places.MapPanel, "Map.Title", _chart.Ready ? _chart.Chart!.Result.Name : null);
        PageHead(places.ReportPanel, "Page.Reports", CountLabel(Math.Min(_situation.Reports.Count, MaximumCountLabel)));
        EmitLayerKeys(places, map, width, height);
        EmitMapArea(places, camera, snapshot, world, view, groups, width, height);
        EmitReports(places, map, width, height);

        void PageHead(in HudRect panel, string title, string? note)
        {
            _skin.Panel(panel, "panel.primary");
            float y = panel.Y + 10 * s;
            _text.Add(HudText.Get(title), panel.X + 14 * s, y, 17 * s, ForgeLineUiPalette.TextPrimary, width, height, panel.Width * .7f, bold: true);
            if (note is not null)
                _text.Add(note, panel.Right - 14 * s - UiFontMetrics.Default.Measure(note, 14 * s), y + 2 * s, 14 * s, ForgeLineUiPalette.TextSecondary, width, height);
            EmitQuad(panel.X + 10 * s, panel.Y + 37 * s, panel.Width - 20 * s, 1, GameplayHudVisualStyle.QuietBorder, width, height);
        }
    }

    private void EmitLayerKeys(in SituationMapLayout places, in SituationMapView map, int width, int height)
    {
        float s = places.Scale;
        for (int i = 0; i < SituationMapLayout.Layers; i++)
        {
            HudRect key = places.LayerKey(i);
            bool on = map.Layers.HasFlag((SituationLayers)(1 << i));
            EmitPageKey(key, HudText.Get(LayerNames[i]), DigitLabel(i + 1), on, map, s, width, height, HudText.Get(LayerHelp[i]));
        }

        float y = places.LayerKey(SituationMapLayout.Layers - 1).Bottom + 18 * s, x = places.LayerPanel.X + 14 * s, step = 28 * s;
        if (y + 6 * step > places.LayerPanel.Bottom) return;
        _text.Add(HudText.Get("Map.Symbols"), x, y, 14 * s, ForgeLineUiPalette.TextSecondary, width, height);
        for (int i = 0; i < 5; i++)
        {
            MapSide side = i < 4 ? (MapSide)i : MapSide.Enemy;
            y += step;
            if (y + step > places.LayerPanel.Bottom) return;
            _skin.Symbol(x, y - 5 * s, 24 * s, side, RtsUiIcon.SymbolUnidentified, MapSymbolCatalog.Color(side, _displaySettings), reported: i == 4, sign: false);
            _text.Add(HudText.Get(SideNames[i]), x + 34 * s, y - 2 * s, 14 * s, ForgeLineUiPalette.TextPrimary, width, height, places.LayerPanel.Width - 60 * s);
        }
    }

    /// <summary>A key at the edge of a page: its words, and the key of the keyboard at the right. A layer that is on is inverted.</summary>
    private void EmitPageKey(in HudRect key, string label, string prompt, bool on, in SituationMapView map, float s, int width, int height, string help = "")
    {
        if (!_skin.Panel(key, "control.button_compact")) EmitQuad(key, GameplayHudVisualStyle.PanelRaised, width, height);
        bool hovered = map.HasPointer && key.Contains(map.PointerPosition);
        if (on || hovered) EmitQuad(new(key.X + s, key.Y + s, key.Width - 2 * s, key.Height - 2 * s), on ? GameplayHudVisualStyle.Focus : GameplayHudVisualStyle.PanelHovered, width, height);
        Vector4 color = on ? GameplayHudVisualStyle.TextInverse : GameplayHudVisualStyle.TextPrimary;
        float promptWidth = UiFontMetrics.Default.Measure(prompt, 14 * s, true), room = key.Width - 32 * s - promptWidth;
        bool two = help.Length > 0 && key.Height >= 38 * s;
        float middle = key.Y + key.Height * .5f;
        Fitted(label, key.X + 11 * s, two ? middle - 18 * s : middle - 10 * s, 15 * s, on);
        if (two) Fitted(help, key.X + 11 * s, middle + 1 * s, 14 * s, false);
        var box = new HudRect(key.Right - promptWidth - 15 * s, middle - 9 * s, promptWidth + 8 * s, 18 * s);
        EmitFrame(box, 1, color with { W = .6f }, width, height);
        _text.AddCentered(prompt, box, 14 * s, color, width, height, true);

        void Fitted(string words, float x, float y, float size, bool bold)
        {
            float needed = UiFontMetrics.Default.Measure(words, size, bold);
            _text.Add(words, x, y, needed <= room ? size : MathF.Max(size * .78f, size * room / needed * .99f), color, width, height, room, bold: bold);
        }
    }

    private void EmitFrame(in HudRect box, float line, Vector4 color, int width, int height)
    {
        EmitQuad(box with { Height = line }, color, width, height);
        EmitQuad(new(box.X, box.Bottom - line, box.Width, line), color, width, height);
        EmitQuad(new(box.X, box.Y + line, line, box.Height - 2 * line), color, width, height);
        EmitQuad(new(box.Right - line, box.Y + line, line, box.Height - 2 * line), color, width, height);
    }

    private void EmitMapArea(in SituationMapLayout places, RtsCamera camera, PresentationSnapshot snapshot, in AxisAlignedBounds world, in RtsInformationLayerView view,
        CombatGroupOverviewView groups, int width, int height)
    {
        float s = places.Scale;
        HudRect map = places.Map;
        SituationLayers layers = view.SituationMap.Layers;
        _chartMap = map;
        _mapLabels.Clear();
        if (!_chart.Ready) EmitQuad(map, ForgeLineUiPalette.BackgroundRaised, width, height);
        PlayerId player = snapshot.PlayerExperience?.Player ?? new PlayerId(1);
        RtsMinimapFrame model = _minimapScratch.Update(snapshot, world, player, view.SelectedEntities, groups.ActiveMembers);
        EmitFog(model, map, width, height);
        EmitMapGrid(map, world, 1.35f * s, width, height);
        EmitFrame(map, 1, ForgeLineUiPalette.Edge, width, height);

        _skin.IconClip(map);
        _text.Clip = map;
        if (RtsStrategicOverlayHudModel.IsCurrent(snapshot, view.SituationMap.Mode) && snapshot.StrategicOverlay is { } data) EmitMapData(data, layers, map, world, s, width, height);
        if (layers.HasFlag(SituationLayers.Mines))
            foreach (ObstacleView item in snapshot.Obstacles.Obstacles.Each()) EmitMapObstacle(item, map, world, s, width, height);
        if (layers.HasFlag(SituationLayers.Movement))
            foreach (SituationArrow arrow in _situation.Arrows.Each()) EmitMapArrow(arrow, snapshot.StrategicOverlay?.Sectors, map, world, s, width, height);
        if (layers.HasFlag(SituationLayers.FireAreas))
            foreach (SituationFireArea area in (snapshot.Situation?.FireAreas).Each())
            {
                Vector4 color = area.Smoke ? ForgeLineUiPalette.TextSecondary : ForgeLineUiPalette.Critical;
                EmitMapCircle(area.Target, area.RadiusMeters, 9 * s, color, dashed: true, map, world, s, width, height, .22f);
                EmitMapLabel(HudText.Get(area.Smoke ? "Map.Smoke" : "Map.Fire"), MapGrid.OnMap(area.Target, map, world) + new Vector2(0, 14 * s), s, width, height);
            }
        if (layers.HasFlag(SituationLayers.Objectives)) EmitMapObjectives(model, snapshot, map, world, s, width, height, view.SituationMap.HasPointer ? view.SituationMap.PointerPosition : null);
        if (layers.HasFlag(SituationLayers.Units))
        {
            _mapSymbols.Update(snapshot, player, map, world, s);
            _overviewSelection.Clear();
            foreach (EntityId entity in view.SelectedEntities ?? []) _overviewSelection.Add(entity);
            EmitSymbols(_mapSymbols, snapshot, map, default, view.SituationMap.HasPointer && map.Contains(view.SituationMap.PointerPosition) ? _mapSymbols.Pick(view.SituationMap.PointerPosition) : -1,
                details: false, strength: 1, s, width, height);
        }
        _skin.IconClip(new(0, 0, width, height));
        _text.Clip = null;

        Span<Vector2> footprint = stackalloc Vector2[RtsMinimapCameraFootprint.MaximumCorners];
        int corners = RtsMinimapCameraFootprint.Project(camera, map, world, width, height, footprint);
        for (int edge = 0; edge < corners; edge++) EmitPixelLine(footprint[edge], footprint[(edge + 1) % corners], MathF.Max(1, s), ForgeLineUiPalette.Accent with { W = .7f }, width, height);

        Span<char> buffer = stackalloc char[160];
        var foot = new HudTextBuilder(buffer);
        foot.Append(HudText.Get("Map.Grid")); foot.Append(" "); foot.Append((int)MapGrid.SquareMeters(world)); foot.Append(" m");
        if (_chart.Ready) { foot.Append("     "); foot.Append(HudText.Get("Map.Contour")); foot.Append(" "); foot.Append((int)_chart.Chart!.Result.ContourMeters); foot.Append(" m"); }
        if (view.SituationMap.HasPointer && map.Contains(view.SituationMap.PointerPosition))
        {
            foot.Append("     "); foot.Append(HudText.Get("Map.Pointer")); foot.Append(" ");
            Span<char> square = stackalloc char[8];
            foot.Append(square[..MapGrid.Square(square, world, MapGrid.Place(view.SituationMap.PointerPosition, map, world))]);
            if (float.IsFinite(view.SituationMap.PointerHeight))
            { foot.Append(", "); foot.Append(HudText.Get("Map.Height")); foot.Append(" "); foot.Append((int)MathF.Round(view.SituationMap.PointerHeight)); foot.Append(" m"); }
        }
        _text.Add(foot.Written, places.MapPanel.X + 14 * s, places.MapPanel.Bottom - 25 * s, 14 * s, ForgeLineUiPalette.TextSecondary, width, height, places.MapPanel.Width - 28 * s);
    }

    /// <summary>Supply, energy, sight and front, from the same data as the layers of the minimap.</summary>
    private void EmitMapData(StrategicOverlaySnapshot data, SituationLayers layers, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        _circles.Clear();
        if (layers.HasFlag(SituationLayers.Sight))
            foreach (StrategicSensorReadModel sensor in data.Sensors.Each())
            {
                EmitRange(sensor.WorldPosition, sensor.VisualRangeMeters, ForgeLineUiPalette.Own with { W = .55f }, false, map, world, s, width, height);
                EmitRange(sensor.WorldPosition, sensor.RadarRangeMeters, ForgeLineUiPalette.Unknown with { W = .6f }, true, map, world, s, width, height);
            }
        if (layers.HasFlag(SituationLayers.Supply))
        {
            foreach (StrategicLogisticsLinkReadModel link in data.LogisticsLinks.Each())
                EmitDashes(MapGrid.OnMap(link.SourcePosition, map, world), MapGrid.OnMap(link.DestinationPosition, map, world), 2 * s, 8 * s,
                    link.Enabled ? ForgeLineUiPalette.Own : ForgeLineUiPalette.Critical, width, height);
            foreach (StrategicSupplyReadModel supply in data.Supply.Each())
            {
                if (supply.IsProvider && supply.ProviderEnabled)
                    EmitRange(supply.WorldPosition, supply.ResupplyRangeMeters, ForgeLineUiPalette.Ready with { W = .7f }, false, map, world, s, width, height);
                if (supply.HasUnitState && supply.Status is BattlefieldSupplyStatus.Critical or BattlefieldSupplyStatus.Unsupplied)
                    EmitMapDot(supply.WorldPosition, 7, ForgeLineUiPalette.Critical, map, world, s, width, height);
            }
        }
        if (layers.HasFlag(SituationLayers.Energy))
            foreach (StrategicPowerEntityReadModel power in data.PowerEntities.Each())
            {
                bool off = power.IsGenerator ? !power.GeneratorEnabled : power.ConsumerState == PowerOperationalState.Offline;
                bool low = power is { IsGenerator: false, ConsumerState: PowerOperationalState.Brownout };
                Vector2 at = MapGrid.OnMap(power.WorldPosition, map, world);
                Vector4 color = off ? ForgeLineUiPalette.Critical : low ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.Ready;
                // A cross without power, a dash with too little, and a full field with enough. Generators are larger.
                float half = (power.IsGenerator ? 6 : 4) * s, line = MathF.Max(1.5f, 2 * s);
                if (off) { EmitPixelLine(at - new Vector2(half), at + new Vector2(half), line, color, width, height); EmitPixelLine(at + new Vector2(half, -half), at + new Vector2(-half, half), line, color, width, height); }
                else if (low) EmitQuad(at.X - half, at.Y - line * .5f, 2 * half, line, color, width, height);
                else EmitQuad(at.X - half, at.Y - half, 2 * half, 2 * half, color, width, height);
            }
        if (layers.HasFlag(SituationLayers.Front) && data.Sectors is { } sectors) EmitSectors(sectors, true, map, world, 1.25f * s, width, height, showUnknown: false);
    }

    private void EmitMapDot(Vector3 place, float pixels, Vector4 color, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        Vector2 at = MapGrid.OnMap(place, map, world);
        EmitQuad(at.X - pixels * s * .5f, at.Y - pixels * s * .5f, pixels * s, pixels * s, color, width, height);
    }

    /// <summary>A squad has many members at almost the same place, and one circle for them is enough.</summary>
    private void EmitRange(Vector3 place, float meters, Vector4 color, bool dashed, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        if (meters <= 0 || _circles.Count >= MaximumCircles || !_circles.Add(((int)(place.X / 60), (int)(place.Z / 60), (int)meters * (dashed ? -1 : 1)))) return;
        EmitMapCircle(place, meters, 0, color, dashed, map, world, s, width, height);
    }

    private void EmitMapCircle(Vector3 place, float meters, float minimumPixels, Vector4 color, bool dashed, in HudRect map, in AxisAlignedBounds world, float s,
        int width, int height, float fill = 0)
    {
        const int Parts = 40;
        Vector2 middle = MapGrid.OnMap(place, map, world), last = default;
        float radius = MathF.Max(minimumPixels, meters * map.Width / (world.Maximum.X - world.Minimum.X));
        for (int i = 0; i <= Parts; i++)
        {
            var (sine, cosine) = MathF.SinCos(i * MathF.Tau / Parts);
            Vector2 point = Vector2.Clamp(middle + new Vector2(cosine, sine) * radius, new(map.X, map.Y), new(map.Right, map.Bottom));
            if (i > 0 && !(dashed && (i & 1) == 0)) EmitPixelLine(last, point, MathF.Max(1, 1.5f * s), color, width, height);
            last = point;
        }
        if (fill <= 0) return;
        for (float y = MathF.Max(map.Y, middle.Y - radius); y < MathF.Min(map.Bottom, middle.Y + radius); y++)
        {
            float half = MathF.Sqrt(MathF.Max(0, radius * radius - (y - middle.Y) * (y - middle.Y))), from = MathF.Max(map.X, middle.X - half);
            EmitQuad(from, y, MathF.Min(map.Right, middle.X + half) - from, 1, color with { W = fill }, width, height);
        }
    }

    private void EmitDashes(Vector2 from, Vector2 to, float line, float dash, Vector4 color, int width, int height)
    {
        float length = Vector2.Distance(from, to);
        if (length < 1) return;
        Vector2 along = (to - from) / length;
        for (float at = 0; at < length; at += 2 * dash) EmitPixelLine(from + along * at, from + along * MathF.Min(length, at + dash), line, color, width, height);
    }

    private void EmitMapObstacle(in ObstacleView item, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        Vector2 a = MapGrid.OnMap(new(item.Bounds.Minimum.X, 0, item.Bounds.Minimum.Z), map, world), b = MapGrid.OnMap(new(item.Bounds.Maximum.X, 0, item.Bounds.Maximum.Z), map, world);
        Vector2 middle = (a + b) * .5f, half = Vector2.Max((b - a) * .5f, new(3 * s));
        Vector4 color = MapSymbolCatalog.Color(item.IsOwn ? MapSide.Own : MapSide.Enemy, _displaySettings);
        var box = new HudRect(middle.X - half.X, middle.Y - half.Y, 2 * half.X, 2 * half.Y);
        // A field with dots for mines, and a cross for wire.
        if (item.IsMinefield)
        {
            EmitQuad(box, color with { W = .3f }, width, height);
            EmitFrame(box, MathF.Max(1, s), color, width, height);
            EmitQuad(middle.X - s, middle.Y - s, 2 * s, 2 * s, color, width, height);
        }
        else
        {
            EmitPixelLine(middle - half, middle + half, MathF.Max(1, s), color, width, height);
            EmitPixelLine(middle + half with { X = -half.X }, middle + half with { Y = -half.Y }, MathF.Max(1, s), color, width, height);
        }
    }

    /// <summary>An arrow for an attack, a dashed way with the time for a movement, and a line with teeth for a defence.</summary>
    private void EmitMapArrow(in SituationArrow arrow, SectorControlSnapshot? sectors, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        Vector4 color = MapSymbolCatalog.Color(MapSide.Own, _displaySettings);
        Vector2 from = MapGrid.OnMap(arrow.From, map, world), to = MapGrid.OnMap(arrow.To, map, world);
        if (arrow.Kind == SituationArrowKind.Defence)
        {
            Vector2 enemy = TowardsFront(arrow.From, sectors), side = new(-enemy.Y, enemy.X);
            float half = (12 + 2 * MathF.Min(arrow.Count, 12)) * s;
            Vector2 middle = from + enemy * 20 * s;
            EmitPixelLine(middle - side * half, middle + side * half, 2.5f * s, color, width, height);
            for (int i = -1; i <= 1; i++) EmitPixelLine(middle + side * half * i * .8f, middle + side * half * i * .8f + enemy * 6 * s, 2 * s, color, width, height);
            return;
        }

        float length = Vector2.Distance(from, to);
        if (length < 14 * s) return;
        Vector2 along = (to - from) / length, across = new(-along.Y, along.X);
        bool attack = arrow.Kind == SituationArrowKind.Attack;
        float head = (attack ? 15 : 9) * s;
        Vector2 neck = to - along * head;
        if (attack) EmitPixelLine(from, neck, 4 * s, color, width, height);
        else EmitDashes(from, neck, (arrow.Kind == SituationArrowKind.Supply ? 1.5f : 2.5f) * s, (arrow.Kind == SituationArrowKind.Supply ? 4 : 8) * s, color, width, height);
        EmitTriangle(to, neck + across * head * .55f, neck - across * head * .55f, color, width, height);
        if (arrow.Kind == SituationArrowKind.Supply && arrow.Seconds < 1) return;

        Span<char> buffer = stackalloc char[64];
        string words = HudText.Get("Map.Order" + arrow.Kind);
        words.CopyTo(buffer);
        int used = words.Length;
        if (arrow.Seconds >= 1)
        {
            ", ".CopyTo(buffer[used..]); used += 2;
            used += ReadoutFormat.ShortClock(buffer[used..], TimeSpan.FromSeconds(MathF.Min(arrow.Seconds, 35_999)));
        }
        EmitMapLabel(buffer[..used], Vector2.Lerp(from, to, .5f), s, width, height);
    }

    private static Vector2 TowardsFront(Vector3 place, SectorControlSnapshot? sectors)
    {
        Vector2 found = -Vector2.UnitY;
        float nearest = float.PositiveInfinity;
        foreach (FrontLineSegment segment in (sectors?.Front).Each())
        {
            Vector3 way = (segment.Start + segment.End) * .5f - place;
            float distance = way.X * way.X + way.Z * way.Z;
            if (distance < nearest && distance > 1) (nearest, found) = (distance, Vector2.Normalize(new(way.X, way.Z)));
        }
        return found;
    }

    private void EmitTriangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color, int width, int height)
    {
        if (_vertexCount + 3 > _vertexLimit) return;
        foreach (Vector2 point in (ReadOnlySpan<Vector2>)[a, b, c]) _vertices[_vertexCount++] = new(new(point.X / width * 2 - 1, 1 - point.Y / height * 2), color);
    }

    /// <summary>The first words at a place stay. Others that would cover them are left out.</summary>
    private void EmitMapLabel(ReadOnlySpan<char> words, Vector2 middle, float s, int width, int height)
    {
        float room = UiFontMetrics.Default.Measure(words, 14 * s, true) + 6 * s;
        var box = new HudRect(middle.X - room * .5f, middle.Y - 8 * s, room, 17 * s);
        foreach (HudRect other in _mapLabels) if (other.Intersects(box)) return;
        _mapLabels.Add(box);
        EmitSymbolText(words, middle.X, box.Y, s, 1, width, height);
    }

    /// <summary>Resources, command cores and the houses that somebody holds.</summary>
    private void EmitMapObjectives(in RtsMinimapFrame model, PresentationSnapshot snapshot, in HudRect map, in AxisAlignedBounds world, float s, int width, int height, Vector2? pointer)
    {
        for (int i = 0; i < model.Symbols.Count; i++)
        {
            RtsMinimapSymbol symbol = model.Symbols[i];
            Vector2 at = MapGrid.OnMap(symbol.WorldPosition, map, world);
            if (symbol.Kind == RtsMinimapSymbolKind.Resource) EmitIcon(symbol.Icon, at.X - 9 * s, at.Y - 9 * s, 18 * s, width, height);
            else if (symbol.Kind == RtsMinimapSymbolKind.Objective)
                EmitFrame(new(at.X - 24 * s, at.Y - 24 * s, 48 * s, 48 * s), MathF.Max(1, 2 * s), ForgeLineUiPalette.Accent, width, height);
        }
        // The deposit under the pointer comes first, because the first words at a place stay.
        foreach (DepositView deposit in snapshot.Deposits.Each()) if (Pointed(deposit, map, world)) EmitMapDeposit(deposit, true, map, world, s, width, height);
        foreach (DepositView deposit in snapshot.Deposits.Each()) if (!Pointed(deposit, map, world)) EmitMapDeposit(deposit, false, map, world, s, width, height);

        bool Pointed(in DepositView deposit, in HudRect area, in AxisAlignedBounds bounds) =>
            pointer is { } place && Vector2.DistanceSquared(place, MapGrid.OnMap(deposit.Position, area, bounds)) < 12 * s * 12 * s;
        foreach (StrongholdOccupants held in snapshot.Strongholds.Occupied.Each())
        {
            Vector4 color = held.IsContested ? ForgeLineUiPalette.Warning : MapSymbolCatalog.Color(held.Own > 0 ? MapSide.Own : MapSide.Enemy, _displaySettings);
            Vector2 place = held.View.Building.Walls.Middle, at = MapGrid.OnMap(new(place.X, 0, place.Y), map, world);
            EmitFrame(new(at.X - 6 * s, at.Y - 6 * s, 12 * s, 12 * s), MathF.Max(1, 2 * s), color, width, height);
        }
    }

    /// <summary>A bar for the amount and a frame for the side that extracts here. What nobody sees any more is pale.</summary>
    private void EmitMapDeposit(in DepositView deposit, bool pointed, in HudRect map, in AxisAlignedBounds world, float s, int width, int height)
    {
        Vector2 at = MapGrid.OnMap(deposit.Position, map, world);
        float strength = deposit.IsCurrent ? 1 : .55f;
        bool held = deposit.Holder is MapSide.Own or MapSide.Enemy;
        if (held) EmitFrame(new(at.X - 11 * s, at.Y - 11 * s, 22 * s, 22 * s), MathF.Max(1, 1.5f * s), MapSymbolCatalog.Color(deposit.Holder, _displaySettings) with { W = strength }, width, height);
        var bar = new HudRect(at.X - 9 * s, at.Y + 12 * s, 18 * s, MathF.Max(2, 3 * s));
        EmitQuad(bar, ForgeLineUiPalette.BackgroundRaised, width, height);
        bool low = deposit.Left is { } left && left.TotalSeconds < DepositWatch.WarningSeconds;
        EmitQuad(bar with { Width = bar.Width * (float)deposit.Fraction }, (low ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.TextPrimary) with { W = strength }, width, height);
        if (!pointed && (!held || deposit.Left is null)) return;
        Span<char> words = stackalloc char[96];
        int length = pointed ? deposit.Write(words, deposit.IsOwn) : ReadoutFormat.ShortClock(words, deposit.Left!.Value);
        EmitMapLabel(words[..length], at + new Vector2(0, 24 * s), s, width, height);
    }

    private void EmitReports(in SituationMapLayout places, in SituationMapView map, int width, int height)
    {
        float s = places.Scale;
        var (reports, titles, _, balance) = _situation;
        int selected = Math.Clamp(map.Selected, 0, Math.Max(0, reports.Count - 1)), first = places.First(selected);
        if (reports.Count == 0)
            _text.Add(HudText.Get("Alert.None"), places.ReportPanel.X + 14 * s, places.Row(0).Y + 12 * s, 15 * s, ForgeLineUiPalette.TextSecondary, width, height);
        Span<char> clock = stackalloc char[24];
        Span<(HudRect Area, Vector4 Color)> parts = stackalloc (HudRect, Vector4)[HudLevelMark.MaximumParts];
        for (int line = 0; line < places.Rows && first + line < reports.Count; line++)
        {
            SituationReport report = reports[first + line];
            HudRect row = places.Row(line);
            bool hovered = map.HasPointer && row.Contains(map.PointerPosition);
            if (hovered || first + line == selected) EmitQuad(row, hovered ? GameplayHudVisualStyle.PanelHovered : GameplayHudVisualStyle.PanelSelected, width, height);
            if (first + line == selected) EmitQuad(row with { Width = 3 * s }, GameplayHudVisualStyle.Focus, width, height);
            EmitQuad(row.X + 8 * s, row.Bottom - 1, row.Width - 16 * s, 1, GameplayHudVisualStyle.QuietBorder, width, height);
            float x = row.X + 14 * s, y = row.Y + row.Height * .5f;
            // An old report has a broken frame and quiet words, a movement without a type the frame of something unknown.
            if (report.Kind == SituationReportKind.Warning)
            {
                var level = report.Severity switch { AlertSeverity.Critical => HudAlertSeverity.Critical, AlertSeverity.Warning => HudAlertSeverity.Warning, _ => HudAlertSeverity.Information };
                foreach (var (area, color) in parts[..HudLevelMark.Create(level, x + 4 * s, y - 9 * s, 18 * s, 1, parts)]) EmitQuad(area, color, width, height);
            }
            else _skin.Symbol(x, y - 14 * s, 28 * s, report.Side, report.Type, MapSymbolCatalog.Color(report.Side, _displaySettings) with { W = report.IsOld ? .6f : 1 }, report.IsOld);
            float words = x + 42 * s, room = row.Right - 10 * s - words, needed = UiFontMetrics.Default.Measure(titles[first + line], 15 * s);
            _text.Add(titles[first + line], words, y - 20 * s, needed <= room ? 15 * s : MathF.Max(11.5f, 15 * room / needed * .99f) * s, report.IsOld ? ForgeLineUiPalette.TextMuted : ForgeLineUiPalette.TextPrimary, width, height, room);
            string age = HudText.Get("Report.Age");
            age.CopyTo(clock);
            clock[age.Length] = ' ';
            int used = age.Length + 1 + ReadoutFormat.ShortClock(clock[(age.Length + 1)..], report.Age);
            _text.Add(clock[..used], words, y + 1 * s, 14 * s, report.IsOld ? ForgeLineUiPalette.TextMuted : ForgeLineUiPalette.TextSecondary, width, height, room);
        }

        if (!places.Balance.IsEmpty) EmitBalance(places.Balance, balance, s, width, height);
        EmitPageKey(places.JumpKey, HudText.Get("Map.Jump"), HudText.Get("Map.Enter"), false, map, s, width, height);
        EmitPageKey(places.CloseKey, HudText.Get("Map.Close"), _bindings.Prompt(GameplayAction.Overlay), false, map, s, width, height);
    }

    private void EmitBalance(in HudRect area, SituationBalance[] rows, float s, int width, int height)
    {
        _text.Add(HudText.Get("Map.Balance"), area.X, area.Y + 8 * s, 14 * s, ForgeLineUiPalette.TextSecondary, width, height);
        float y = area.Y + 32 * s, left = area.X + 104 * s, right = area.Right - 34 * s;
        Vector4 own = MapSymbolCatalog.Color(MapSide.Own, _displaySettings), enemy = MapSymbolCatalog.Color(MapSide.Enemy, _displaySettings);
        foreach (SituationBalance row in rows)
        {
            _text.Add(HudText.Get(row.Label), area.X, y, 14 * s, ForgeLineUiPalette.TextPrimary, width, height, left - area.X - 28 * s);
            _text.AddCentered(CountLabel(row.Own), new(left - 32 * s, y, 28 * s, 18 * s), 14 * s, ForgeLineUiPalette.TextPrimary, width, height, true);
            _text.AddCentered(CountLabel(row.Enemy), new(right + 4 * s, y, 28 * s, 18 * s), 14 * s, ForgeLineUiPalette.TextPrimary, width, height, true);
            var bar = new HudRect(left, y + 4 * s, right - left, 10 * s);
            if (row.Own + row.Enemy == 0) EmitQuad(bar, GameplayHudVisualStyle.QuietBorder, width, height);
            else
            {
                float split = bar.Width * row.Own / (row.Own + row.Enemy);
                EmitQuad(bar with { Width = split }, own, width, height);
                // Stripes for the enemy, so that the parts differ without color.
                EmitQuad(new(bar.X + split, bar.Y, bar.Width - split, bar.Height), enemy with { W = .35f }, width, height);
                for (float x = bar.X + split; x < bar.Right; x += 6 * s) EmitQuad(x, bar.Y, MathF.Min(3 * s, bar.Right - x), bar.Height, enemy, width, height);
            }
            y += 27 * s;
        }
        _text.Add(HudText.Get("Map.BalanceNote"), area.X, y + 2 * s, 14 * s, ForgeLineUiPalette.TextMuted, width, height, area.Width);
    }

    private static string DigitLabel(int digit) => digit switch { 1 => "1", 2 => "2", 3 => "3", 4 => "4", 5 => "5", 6 => "6", 7 => "7", 8 => "8", _ => "9" };
}
