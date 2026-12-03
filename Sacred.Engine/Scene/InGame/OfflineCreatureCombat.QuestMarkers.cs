using System.Collections.Generic;
using System.Linq;
using Sacred.GameplayHost.Scripting;
using Sacred.GameplayHost.World;
using Sacred.World.Particles;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class OfflineCreatureCombat
{
    private void AddNonHostileQuestMarkers(List<WorldCreatureMarker> result)
    {
        var floor = surface();
        foreach (var (creature, model) in creatures.OfflineCreatures)
        {
            if (creature.Placement.ScriptSurfaceLevel.GetValueOrDefault() != floor ||
                (_vitals.TryGetValue(creature.Reference, out var vitals) && vitals.Current <= 0))
                continue;
            var quest = creatures.IsOfflineQuestTarget(creature);
            var elite = creature.Placement.ScriptCreatureLevel == WorldCreatureScriptLevel.SpecialHealthRequestLevel;
            if ((!quest && !elite) || result.Any(marker => marker.Reference == creature.Reference)) continue;
            var radius = (creature.Definition.ModelDesc.BlockRadius is 0 ? 50 : creature.Definition.ModelDesc.BlockRadius) >> 1;
            var height = GameplayProjectileCoordinates.FromScene(new(0, 0, model.GroundPlaneZ)).Z;
            result.Add(new(creature.Reference, Position(model), height, radius, 0, 0, 0, false, false, elite)
                { QuestTarget = quest });
        }
    }
}
