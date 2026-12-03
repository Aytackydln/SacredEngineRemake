using System.Collections.Generic;
using Sacred.GameplayHost.World;

namespace Sacred.Engine.Scene.InGame;

internal sealed partial class DoorSceneController
{
    internal IEnumerable<(GameplayWorldObject Creature, SceneModel Model)> OfflineCreatures
    {
        get
        {
            if (_gameplay.IsNetwork) yield break;
            foreach (var (reference, model) in _models)
                if (_gameplay.Objects.TryGetValue(reference, out var creature) && creature.Definition.ModelDesc.IsCreature)
                    yield return (creature, model);
        }
    }

    public IEnumerable<WorldFocusTarget> FocusTargets
    {
        get
        {
            foreach (var (id, placement) in _desiredModels)
                if ((_gameplay.IsNetwork || !_offlineDeaths.ContainsKey(id)) &&
                    _gameplay.Objects.TryGetValue(id, out var obj) && obj.CanInteract && _models.TryGetValue(id, out var model))
                    yield return new WorldFocusTarget(id, new(model.Position.X, model.Position.Y), model);
        }
    }

    public bool TryToggleFocused(uint id) => HasFocusTarget(id) && _desiredModels.TryGetValue(id, out var placement) &&
        TryToggle(placement);

    public bool HasFocusTarget(uint id) => (_gameplay.IsNetwork || !_offlineDeaths.ContainsKey(id)) && _desiredModels.ContainsKey(id) &&
        _gameplay.Objects.TryGetValue(id, out var obj) && obj.CanInteract && _models.ContainsKey(id);
}
