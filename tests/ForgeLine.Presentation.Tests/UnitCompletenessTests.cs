using System.Text.Json;
using ForgeLine.Combat;
using ForgeLine.Game;
using ForgeLine.Navigation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>A new unit that lacks a line somewhere fails here and not in the middle of a match. docs/AddingUnits.md lists the steps.</summary>
public sealed class UnitCompletenessTests
{
    private static readonly string Root = FindRoot();
    private static readonly Lazy<HashSet<string>> SourceAssets = new(ReadSourceAssets);

    public static TheoryData<uint> Units() => [.. DirectorateContent.CreateUnitCatalog().Definitions.Select(static unit => unit.Id.Value)];

    [Theory]
    [MemberData(nameof(Units))]
    public void EveryUnitHasEverythingThatThePlayerSeesAndHears(uint id)
    {
        UnitDefinition unit = DirectorateContent.CreateUnitCatalog()[new(id)];
        Assert.True(UnitPresentationCatalog.TryGet(unit.Id, out UnitPresentationDefinition? look), $"{unit.DisplayName} is missing in UnitPresentations.cs.");
        Assert.True(Enum.IsDefined(look.Icon) && look.Icon != RtsUiIcon.None);
        Assert.True(look.SelectionType is >= SelectionType.Infantry and < SelectionType.Other);
        Assert.InRange(look.ShortName.Length, 2, 6);
        Assert.NotEqual("UNIT", look.ShortName);

        bool infantry = unit.Roles.HasFlag(UnitRole.Infantry);
        // Something that flies does not hang on springs.
        Assert.Equal(!infantry && unit.Flight is null, look.Vehicle.HasValue);
        Assert.Equal(!infantry, look.IdleSound != WorldAudioCue.None);
        Assert.Equal(!infantry, look.MoveSound != WorldAudioCue.None);
        Assert.Equal(unit.MovementClass is NavigationMovementClass.Tracked or NavigationMovementClass.Heavy, look.IsTracked);
        Assert.Equal(unit.Roles.HasFlag(UnitRole.SupportWeapon), look.CrewWeapon != CrewWeapon.None);
        Assert.Equal(unit.SteersMissiles && infantry, look.CrewWeapon == CrewWeapon.GuidedMissile);

        string?[] needed = [look.MeshAssetId, look.Lod1AssetId, look.Lod2AssetId, look.TurretMeshAssetId, look.DamagedAssetId, look.CriticalAssetId,
            look.WreckAssetId, look.MaterialAssetId, look.CollisionAssetId, look.StrategicSymbolAssetId];
        Assert.Equal([], needed.OfType<string>().Where(static asset => !SourceAssets.Value.Contains(asset)));
        Assert.Contains($"| {unit.DisplayName} |", File.ReadAllText(Path.Combine(Root, "docs", "AddingUnits.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void TheNamesInNarrowPlacesAreAllDifferentAndNoDescriptionIsLeftOver()
    {
        UnitPresentationDefinition[] all = [.. UnitPresentationCatalog.All];
        Assert.Equal(all.Length, all.Select(static unit => unit.ShortName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(DirectorateContent.CreateUnitCatalog().Definitions.Select(static unit => unit.Id), all.Select(static unit => unit.Unit));
    }

    [Fact]
    public void AllSoldiersOfABattleFitIntoTheMemoryForSkinsAndMotions()
    {
        Assert.InRange(SourceAssets.Value.Count(static asset => asset.StartsWith("skin.", StringComparison.Ordinal)), 1, ResidentAssetStore.MaximumLoadedSkins);
        Assert.InRange(SourceAssets.Value.Count(static asset => asset.StartsWith("animation.", StringComparison.Ordinal)), 1, ResidentAssetStore.MaximumLoadedClips);
    }

    private static HashSet<string> ReadSourceAssets()
    {
        HashSet<string> found = new(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Root, "assets", "source", "units"), "*.asset.json", SearchOption.AllDirectories))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            found.Add(document.RootElement.GetProperty("id").GetString()!);
        }

        return found;
    }

    private static string FindRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "ForgeLine.sln"))) return path.FullName;
        throw new DirectoryNotFoundException("ForgeLine.sln was not found.");
    }
}
