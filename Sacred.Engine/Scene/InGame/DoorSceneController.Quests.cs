using System.Numerics;
using Sacred.GameplayHost.World;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class DoorSceneController
{
    internal Vector2? OfflineMainQuestTarget => (_gameplay as SacredOfflineObjectWorld)?.MainQuestTarget;
    internal bool IsOfflineQuestTarget(GameplayWorldObject actor) =>
        (_gameplay as SacredOfflineObjectWorld)?.IsQuestTarget(actor) == true;

    internal void NotifyOfflineCreatureDefeated(GameplayWorldObject creature) =>
        (_gameplay as SacredOfflineObjectWorld)?.OnCreatureDefeated(creature);

    internal string OfflineQuestStatus(int number, bool enter) => _gameplay is SacredOfflineObjectWorld world
        ? enter ? world.EnterQuest(number) : world.DescribeQuest(number)
        : "Offline quest controls require a single-player scene.";
}
