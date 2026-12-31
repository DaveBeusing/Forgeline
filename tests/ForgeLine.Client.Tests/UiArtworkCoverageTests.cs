using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class UiArtworkCoverageTests
{
    private static readonly int[] PortraitSizes = [48, 64, 96, 128, 256];
    private static string Root
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Missing repository.");
        }
    }
    private static string Source => Path.Combine(Root, "assets/source/ui/directorate/artwork");

    [Fact]
    public void EveryCurrentSemanticEnumHasAnExplicitVisualOrNoneException()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Source, "artwork.catalog.json")));
        JsonElement[] bindings = document.RootElement.GetProperty("bindings").EnumerateArray().ToArray();
        HashSet<string> roles = document.RootElement.GetProperty("sprites").EnumerateArray().Select(static s => s.GetProperty("logicalRole").GetString()!).ToHashSet(StringComparer.Ordinal);
        Type[] domains = [typeof(RtsUiIcon), typeof(GameplayAction), typeof(PlayerActionRequestKind), typeof(MainMenuCommand), typeof(PauseMenuCommand),
            typeof(StrategicOverlayMode), typeof(FrontendSettingsSection), typeof(FrontendSettingsField), typeof(RtsMinimapSymbolKind),
            typeof(TacticalTargetingMode), typeof(BattlefieldSupplyStatus), typeof(PlayerCommandFeedbackState), typeof(UnitPresentationDamageState), typeof(BuildingPresentationState)];
        foreach (Type domain in domains)
        {
            JsonElement[] actual = bindings.Where(b => b.GetProperty("domain").GetString() == domain.Name).ToArray();
            string[] expected = Enum.GetNames(domain).Where(n => n != "None" && !(domain == typeof(RtsUiIcon) && MapSymbolCatalog.IsSymbol(Enum.Parse<RtsUiIcon>(n)))).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, actual.Select(static b => b.GetProperty("member").GetString()).Order(StringComparer.Ordinal).ToArray());
            foreach (JsonElement binding in actual) Assert.Contains(binding.GetProperty("role").GetString()!, roles);
        }
        foreach (RtsUiIconDefinition definition in RtsUiIconCatalog.All)
        {
            JsonElement binding = Assert.Single(bindings, b => b.GetProperty("domain").GetString() == nameof(RtsUiIcon) && b.GetProperty("member").GetString() == definition.Icon.ToString());
            Assert.Equal(definition.AssetId, binding.GetProperty("legacyAssetId").GetString());
        }
    }

    [Fact]
    public void EveryMapSymbolComesFromItsOwnCatalog()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "assets/source/ui/directorate/symbols/symbols.catalog.json")));
        // Every order and every form of the pointer has its sign in the same catalog.
        Assert.Equal(Enum.GetNames<RtsCursorKind>().Select(OrderSigns.FileName), TacticalCursorSet.Roles);
        IEnumerable<string> pointers = TacticalCursorSet.Roles.SelectMany(static role => TacticalCursorSet.Sizes.Select(size => $"ui.symbol.directorate.cursor_{role}.p{size}"));
        Assert.Equal(MapSymbolCatalog.RequiredSprites.Concat(OrderSigns.RequiredSprites).Concat(pointers).Order(StringComparer.Ordinal),
            document.RootElement.GetProperty("sprites").EnumerateArray().Select(static s => s.GetProperty("id").GetString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryRealResourceTechnologyAndRosterIdentityHasTheCorrectSource()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Source, "artwork.catalog.json")));
        JsonElement[] sprites = document.RootElement.GetProperty("sprites").EnumerateArray().ToArray();
        foreach (ResourceDefinition resource in InitialResourceDefinitions.CreateCatalog().Definitions)
            Assert.Equal(5, sprites.Count(s => s.GetProperty("logicalRole").GetString() == resource.Key));
        JsonElement[] portraits = sprites.Where(static s => s.GetProperty("logicalRole").GetString()!.StartsWith("portrait.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(100, portraits.Length);
        // Portraits need a capture on real graphics hardware. Until then these units and buildings show their role icon.
        string[] Waiting(string kind) => [.. document.RootElement.GetProperty("intentionalExceptions").EnumerateArray()
            .Where(e => e.TryGetProperty("domain", out JsonElement domain) && domain.GetString() == kind)
            .Select(static e => e.GetProperty("member").GetString()!)];
        string[] waitingUnits = Waiting(nameof(UnitId));
        Assert.Equal(["10", "11", "12", "20", "21", "22", "23", "24", "25", "26", "27", "28", "29", "30", "31", "40", "41", "42", "43", "44", "45", "46", "47", "8", "9"], waitingUnits);
        Assert.DoesNotContain(portraits, p => p.GetProperty("gameplayKind").GetString() == "unit" &&
            waitingUnits.Contains(p.GetProperty("gameplayId").GetUInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        foreach (UnitDefinition unit in DirectorateContent.CreateUnitCatalog().Definitions.Where(u =>
            !waitingUnits.Contains(u.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            Verify("unit", unit.Id.Value, unit.Key, UnitPresentationCatalog.Get(unit.Id).MeshAssetId);
        string[] waiting = Waiting(nameof(BuildingId));
        Assert.Equal(["14", "15", "16", "17", "18", "19", "20", "21", "22", "23", "24", "25"], waiting);
        Assert.DoesNotContain(portraits, p => p.GetProperty("gameplayKind").GetString() == "building" &&
            waiting.Contains(p.GetProperty("gameplayId").GetUInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        foreach (BuildingDefinition building in DirectorateContent.CreateBuildingCatalog().Definitions.Where(b =>
            !waiting.Contains(b.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            Verify("building", building.Id.Value, building.Key, BuildingPresentationCatalog.Get(building.Id).MeshAssetId);
        void Verify(string kind, uint id, string key, string mesh)
        {
            JsonElement[] family = portraits.Where(p => p.GetProperty("gameplayKind").GetString() == kind && p.GetProperty("gameplayId").GetUInt32() == id).ToArray();
            Assert.Equal(PortraitSizes, family.Select(static p => p.GetProperty("width").GetInt32()).Order().ToArray());
            foreach (JsonElement portrait in family)
            {
                Assert.Equal(key, portrait.GetProperty("gameplayKey").GetString());
                Assert.Equal(mesh, portrait.GetProperty("meshAssetId").GetString());
                Assert.True(portrait.GetProperty("requiresIdentifiedPermittedReadModel").GetBoolean());
            }
        }
        string[] technologies = DirectorateTechnologyDefinitions.CreateCatalog().Definitions.Select(static t => t.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(technologies, document.RootElement.GetProperty("bindings").EnumerateArray().Where(static b => b.GetProperty("domain").GetString() == "TechnologyId").Select(static b => b.GetProperty("member").GetString()).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void NativePortraitsMatchCapturedBytesAndUnknownContactsStayGeneric()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Source, "artwork.catalog.json")));
        JsonElement root = document.RootElement;
        JsonElement[] sprites = root.GetProperty("sprites").EnumerateArray().ToArray();
        JsonElement[] captures = root.GetProperty("nativePortraitCapture").GetProperty("captures").EnumerateArray().ToArray();
        Assert.Equal(100, captures.Length);
        foreach (JsonElement capture in captures)
        {
            JsonElement portrait = Assert.Single(sprites, s => s.TryGetProperty("nativeCaptureFile", out JsonElement file) && file.GetString() == capture.GetProperty("file").GetString());
            Assert.Equal(capture.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Source, portrait.GetProperty("file").GetString()!)))));
            Assert.True(capture.GetProperty("repeatPixelsEqual").GetBoolean());
            Assert.Equal(capture.GetProperty("meshRuntimeHash").GetString(), portrait.GetProperty("meshRuntimeHash").GetString());
        }
        JsonElement contact = Assert.Single(root.GetProperty("bindings").EnumerateArray(), b => b.GetProperty("domain").GetString() == nameof(RtsMinimapSymbolKind) && b.GetProperty("member").GetString() == nameof(RtsMinimapSymbolKind.DetectedContact));
        Assert.Equal("marker.detected_contact", contact.GetProperty("role").GetString());
        Assert.DoesNotContain(sprites, static s => s.GetProperty("id").GetString()!.Contains("aviation", StringComparison.Ordinal) || s.GetProperty("id").GetString()!.Contains("railway", StringComparison.Ordinal));
        Assert.All(sprites.Where(static s => s.GetProperty("logicalRole").GetString() == "command.patrol"), static s => Assert.Equal("intentionally_unavailable", s.GetProperty("availability").GetString()));
    }
}
