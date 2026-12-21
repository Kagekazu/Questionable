using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Level = Lumina.Excel.Sheets.Level;
using Map = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Questionable.Functions;

[RegisterSingleton]
internal sealed unsafe class QuestMarks(IDataManager dataManager)
{
    // Quest events are EventHandlerContent.Quest (1) in the high half of the event id.
    private const uint QuestEvent = 0x10000;

    public IReadOnlyList<QuestObject> Objects(ushort questId)
    {
        EventFramework* framework = EventFramework.Instance();
        var handler = framework != null ? framework->GetEventHandlerById(QuestEvent | questId) : null;
        if (handler == null)
            return [];

        List<QuestObject> objects = [];
        foreach (var entry in handler->EventObjects)
        {
            GameObject* gameObject = entry.Value;
            if (gameObject != null)
            {
                objects.Add(new(gameObject->BaseId, (ObjectKind)gameObject->ObjectKind, gameObject->Position,
                    gameObject->GetIsTargetable(), handler->GetNameplateIconForObject(gameObject) != 0));
            }
        }

        return objects;
    }

    public IReadOnlyList<QuestMarker> Markers(ushort questId)
    {
        Map* map = Map.Instance();
        if (map == null)
            return [];

        ExcelSheet<Level> levels = dataManager.GetExcelSheet<Level>();
        List<QuestMarker> markers = [];
        foreach (MarkerInfo info in map->QuestMarkers)
        {
            if (info.ObjectiveId != (QuestEvent | questId) && info.ObjectiveId != questId)
                continue;

            foreach (MapMarkerData data in info.MarkerData)
            {
                Level? level = levels.GetRowOrDefault(data.LevelId);
                markers.Add(new(level?.Object.RowId ?? 0,
                    data.TerritoryTypeId != 0 ? data.TerritoryTypeId : level?.Territory.RowId ?? 0, data.Position, data.Radius));
            }
        }

        return markers;
    }
}

internal readonly record struct QuestObject(uint BaseId, ObjectKind Kind, Vector3 Position, bool Targetable, bool Marked);

internal readonly record struct QuestMarker(uint ObjectId, uint TerritoryId, Vector3 Position, float Radius);
