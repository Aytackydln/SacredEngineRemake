using System;
using System.Globalization;
using Sacred.Engine.Cheats;
using Sacred.Engine.Scene;
using Sacred.World.Map;

namespace Sacred.Engine;

internal sealed partial class SacredGameRuntime
{
    private bool? TrySetWorldMapCheatOption(string option, string value, out string message)
    {
        switch (option)
        {
            case "map-fit" when _scenes.ActiveScene is WorldMapScene mapScene:
                mapScene.FitMap();
                message = "map fitted to viewport";
                return true;
            case "map":
                return TrySetWorldMap(value, out message);
            case "map-ui" when _scenes.ActiveScene is WorldMapScene mapUiScene:
                return mapUiScene.TrySetUiCheat(value, out message);
            case "map-panel" when CheatOptionValues.TryParseBoolean(value, out var mapPanel):
                _worldMapControls.DebugPanelVisible = mapPanel;
                message = $"map debug panel {(mapPanel ? "visible" : "hidden")}";
                return true;
            case "map-names" when CheatOptionValues.TryParseBoolean(value, out var mapNames):
                _worldMapControls.RegionNamesVisible = mapNames;
                message = $"map region names {(mapNames ? "visible" : "hidden")}";
                return true;
            case "minimap" when CheatOptionValues.TryParseBoolean(value, out var minimapVisible):
                _worldMapControls.MinimapVisible = minimapVisible;
                _inGameScene?.SetMinimapVisible(minimapVisible);
                message = $"minimap cheat {(minimapVisible ? "on" : "off")}";
                return true;
            case "map-npcs" when CheatOptionValues.TryParseBoolean(value, out var mapNpcs):
                _worldMapControls.RegionNpcsVisible = mapNpcs;
                message = $"map region NPCs {(mapNpcs ? "visible" : "hidden")}";
                return true;
        }
        message = string.Empty;
        return null;
    }

    private bool TrySetWorldMap(string value, out string message)
    {
        if (value.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            message = $"map {_worldMapControls.SelectedMap}; region names {_worldMapControls.RegionNamesVisible}; NPCs {_worldMapControls.RegionNpcsVisible}";
            return true;
        }
        if (_inGameScene is null || _scenes.ActiveSceneId == GameSceneId.GameLoading)
        {
            message = "Wait for the world to load before opening the map.";
            return true;
        }
        if (value.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            _scenes.RequestSwitch(GameSceneId.InGame);
            message = "map closed";
            return true;
        }
        if (value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["travel", var xText, var yText] &&
            float.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            float.TryParse(yText, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
        {
            message = _scenes.ActiveScene is WorldMapScene map && map.TryTravelTo(new(x, y))
                ? "map travel requested" : "Open the map containing that destination before requesting map travel.";
            return true;
        }
        if (!Enum.TryParse<WorldMapKind>(value, true, out var kind) || !Enum.IsDefined(kind))
        {
            message = "Usage: set map <ancaria|underworld|close|status|travel x y>";
            return true;
        }
        _worldMapControls.SelectedMap = kind;
        _requestedMap = kind;
        _scenes.RequestSwitch(GameSceneId.WorldMap);
        message = $"opening {kind} map";
        return true;
    }

    private WorldMapKind? _requestedMap;

    private void ApplyWorldMapRequest()
    {
        if (_requestedMap is not { } kind || _scenes.ActiveSceneId != GameSceneId.WorldMap) return;
        // Activation selects the player's map; a console request explicitly overrides it.
        _worldMapControls.SelectedMap = kind;
        _requestedMap = null;
    }
}
