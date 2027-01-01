using System.Numerics;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class InfantryMuzzleTests
{
    [Fact]
    public void EverySoldierWithAWeaponFiresFromItsMuzzle()
    {
        RuntimeAssetCatalog assets = RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime"));
        InfantryMuzzles muzzles = InfantryMuzzles.Of(assets);
        int count = 0;
        foreach (UnitPresentationDefinition unit in UnitPresentationCatalog.All)
        {
            if (!assets.TryGet(AssetId.Parse(unit.MeshAssetId), out RuntimeAssetRecord? record) || record?.SkinReference is not { } skin ||
                !record.Sockets.Any(socket => socket.Name == "weapon_muzzle")) continue;
            Vector3 muzzle = muzzles[skin];
            // In front of the soldier and within his reach.
            Assert.True(muzzle.Z > .1f && muzzle.Length() < 3, $"{unit.MeshAssetId}: {muzzle}");
            count++;
        }
        Assert.True(count > 8, $"{count} skins");
        Assert.Same(muzzles, InfantryMuzzles.Of(assets));
    }

    private static string Root()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
