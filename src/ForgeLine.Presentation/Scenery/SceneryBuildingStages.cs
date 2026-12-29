using ForgeLine.Game;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

/// <summary>Projects copied stages into two bits per original settlement-plan slot, including restored/rewound history.</summary>
internal static class SceneryBuildingStages
{
    internal static void Update(SceneryField field, MirroredTable<uint> words,
        SettlementBuildingKnowledgeSnapshot? previous, SettlementBuildingKnowledgeSnapshot? knowledge)
    {
        if (knowledge?.Faction != previous?.Faction || (knowledge?.Revision ?? 0) < (previous?.Revision ?? 0))
            for (int word = field.BuildingStageWordCount; word > 0;) words.Set(--word, 0);
        if (knowledge is null) return;
        foreach (KnownSettlementBuilding building in knowledge.Buildings)
        {
            if (!field.BuildingPlaces.ContainsKey(building.ObjectIndex)) continue;
            int word = building.ObjectIndex >> 4, shift = (building.ObjectIndex & 15) * 2;
            words.Set(word, (words[word] & ~(3u << shift)) | (uint)building.Stage << shift);
        }
    }
}
