// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using FFXIVClientStructs.FFXIV.Application.Network.WorkDefinitions;
using FFXIVClientStructs.FFXIV.Client.Game;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using EventHandler = FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Level = Lumina.Excel.Sheets.Level;
using Map = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Questionable.Functions;

[RegisterSingleton<IQuestMarks, QuestMarks>]
internal sealed unsafe class QuestMarks(IDataManager dataManager, GameGuiAdapter gameGui) : IQuestMarks
{
    private const string TradeWindow = "Request";

    // Quest events are EventHandlerContent.Quest (1) in the high half of the event id.
    private const uint QuestEvent = 0x10000;

    public string? Progress(ushort questId)
    {
        QuestManager* manager = QuestManager.Instance();
        if (manager == null)
            return null;

        QuestWork* work = manager->GetQuestById(questId);
        return work != null ? new QuestProgressInfo(*work).Snapshot : null;
    }

    private static EventHandler* Handler(ushort questId)
    {
        EventFramework* framework = EventFramework.Instance();
        return framework != null ? framework->GetEventHandlerById(QuestEvent | questId) : null;
    }

    public bool IsTodoDone(ushort questId, byte todo)
    {
        QuestEventHandler* handler = (QuestEventHandler*)Handler(questId);
        BattleChara* player = Control.GetLocalPlayer();
        return handler != null && player != null && handler->IsTodoChecked(player, todo);
    }

    public uint EventItem(ushort questId)
    {
        EventHandler* handler = Handler(questId);
        return handler != null ? handler->GetEventItemId() : 0;
    }

    public int ItemCount(uint itemId)
    {
        InventoryManager* inventory = InventoryManager.Instance();
        return inventory == null
            ? 0
            : inventory->GetInventoryItemCount(itemId) + inventory->GetInventoryItemCount(itemId, isHq: true);
    }

    public TradeRequest? Trade()
    {
        if (!gameGui.TryGetAddonByName(TradeWindow, out AtkUnitBase* addon) || !addon->IsVisible)
            return null;

        UIState* state = UIState.Instance();
        if (state == null)
            return null;

        NpcTrade* trade = &state->NpcTrade;
        List<ItemNeed> items = [];
        for (int i = 0; i < trade->Requests.Count && i < trade->Requests.Items.Length; i++)
        {
            NpcTrade.Item item = trade->Requests.Items[i];
            if (item.ItemId != 0)
                items.Add(new ItemNeed(item.ItemId, item.RequiredQuantity, item.WantHQ));
        }

        return new TradeRequest(trade->CanSatisfyRequests(), items);
    }

    public void CancelTrade()
    {
        if (gameGui.TryGetAddonByName(TradeWindow, out AtkUnitBase* addon) && addon->IsVisible)
            new AddonMaster.Request(addon).Cancel();
    }

    public IReadOnlyList<QuestObject>? Objects(ushort questId)
    {
        EventHandler* handler = Handler(questId);
        if (handler == null)
            return null;

        List<QuestObject> objects = [];
        foreach (var entry in handler->EventObjects)
        {
            GameObject* gameObject = entry.Value;
            if (gameObject == null)
                continue;

            objects.Add(new QuestObject(
                gameObject->BaseId,
                (ObjectKind)gameObject->ObjectKind,
                gameObject->Position,
                gameObject->GetIsTargetable(),
                handler->GetNameplateIconForObject(gameObject) != 0,
                gameObject->NamePlateIconId != 0));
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
            // Marker ids are quest row ids (0x10000 + id), like the unaccepted quest markers.
            if (info.ObjectiveId != (QuestEvent | questId) && info.ObjectiveId != questId)
                continue;

            foreach (MapMarkerData data in info.MarkerData)
            {
                Level? level = levels.GetRowOrDefault(data.LevelId);
                markers.Add(new QuestMarker(
                    data.LevelId,
                    level?.Object.RowId ?? 0,
                    data.TerritoryTypeId != 0 ? data.TerritoryTypeId : level?.Territory.RowId ?? 0,
                    data.Position,
                    data.Radius));
            }
        }

        return markers;
    }
}

// An object the quest's event is attached to. Marked is this quest's own icon over it; AnyIcon is whatever
// icon the game shows, which can belong to another quest.
internal readonly record struct QuestObject(uint BaseId, ObjectKind Kind, Vector3 Position, bool Targetable,
    bool Marked, bool AnyIcon = false);

// A map marker for the quest; ObjectId is 0 for an area marker.
internal readonly record struct QuestMarker(uint LevelId, uint ObjectId, uint TerritoryId, Vector3 Position,
    float Radius);

internal sealed record TradeRequest(bool CanSatisfy, IReadOnlyList<ItemNeed> Items);

// Reads straight from the game, so it can be used where IQuestGameState would be a circular dependency.
internal interface IQuestMarks
{
    // Null while the quest is not accepted; changes whenever the game counts progress on it.
    string? Progress(ushort questId);

    // Null when the game has no event for the quest here (not accepted, or nothing of it in this zone).
    IReadOnlyList<QuestObject>? Objects(ushort questId);

    // The tick the game puts next to a to-do in the quest list.
    bool IsTodoDone(ushort questId, byte todo);

    // The key item the quest currently offers to use, 0 for none.
    uint EventItem(ushort questId);

    int ItemCount(uint itemId);

    // The hand-over window, while it is open.
    TradeRequest? Trade();

    void CancelTrade();

    IReadOnlyList<QuestMarker> Markers(ushort questId);
}
