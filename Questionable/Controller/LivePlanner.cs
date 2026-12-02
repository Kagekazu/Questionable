// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Questionable.Controller;

// Picks the next step of a quest without a path from what the game marks right now.
internal static class LivePlanner
{
    // An area's position can sit just under the floor, where navigation finds no ground.
    internal const float AreaPadding = 30f;

    internal static QuestStep? Plan(byte sequence, IReadOnlyList<QuestObject>? objects,
        IReadOnlyList<QuestMarker> markers, uint territoryId, Vector3 player, QuestSequence? draft) =>
        Plan(new LiveState(sequence, objects, markers, territoryId, player) { Draft = draft });

    internal static QuestStep? Plan(LiveState state)
    {
        if (state.Needs.FirstOrDefault(x => x.Source != EItemSource.Unknown) is { Need.ItemId: not 0 } missing)
            return Obtain(missing.Need, missing.Source);

        EInteractionType talk = state.Sequence == 255 ? EInteractionType.CompleteQuest : EInteractionType.Interact;
        HashSet<uint> wanted = [.. state.Objectives.Select(x => x.DataId)];

        // Nearby objects first: they are exact, while a marker can stand for a whole area. An event object that
        // is merely targetable can belong to another part of the quest, so the sheet has to name it.
        if (state.Objects?.Where(x => x.BaseId != 0 && IsActive(x) && (wanted.Count == 0 || x.Marked || wanted.Contains(x.BaseId)))
                .OrderBy(x => wanted.Contains(x.BaseId) ? 0 : 1)
                .ThenBy(x => x.Marked ? 0 : 1)
                .ThenBy(x => Vector3.Distance(x.Position, state.Player))
                .Cast<QuestObject?>()
                .FirstOrDefault() is { } target)
        {
            QuestStep step = target.Kind == ObjectKind.BattleNpc
                ? Fight(target.BaseId, target.Position, state.TerritoryId)
                : new QuestStep(talk, target.BaseId, target.Position, state.TerritoryId);
            return WithItem(WithHint(step, state.Draft), state);
        }

        QuestMarker? marker = state.Markers
            .OrderBy(x => wanted.Contains(x.ObjectId) ? 0 : 1)
            .ThenBy(x => x.TerritoryId == state.TerritoryId ? 0 : 1)
            .ThenBy(x => Vector3.Distance(x.Position, state.Player))
            .Cast<QuestMarker?>()
            .FirstOrDefault();

        // The sheet still knows the target when the map shows nothing (another zone, or a quest that isn't tracked).
        marker ??= state.Objectives
            .Select(x => state.Locate?.Invoke(x.DataId))
            .FirstOrDefault(x => x != null);
        if (marker is not { } place)
            return null;

        if (place.ObjectId != 0)
        {
            QuestStep step = new(talk, place.ObjectId, place.Position, place.TerritoryId);
            return WithItem(WithHint(step, state.Draft), state);
        }

        // An area marker: either a fight in that area, or something happens on arrival.
        Vector3 area = place.Position with { Y = place.Position.Y + AreaPadding };
        if (state.Draft?.Steps.FirstOrDefault(x => x.InteractionType == EInteractionType.Combat) is { } fight)
        {
            QuestStep step = Copy(fight);
            step.TerritoryId = place.TerritoryId;
            step.Position = AtSpawn(step, area, state) ?? area;
            return step;
        }

        return new QuestStep(EInteractionType.WalkTo, dataId: null, area, place.TerritoryId);
    }

    // Event objects carry no icon; the game hides them from targeting once they are done.
    internal static bool IsActive(QuestObject target) =>
        target.Targetable && (target.Marked || target.Kind == ObjectKind.EventObj);

    // The game has the quest's event on the object but no longer offers it: nothing left to do there.
    internal static bool LooksDone(QuestObject target) =>
        target.Kind == ObjectKind.EventObj
            ? !target.Targetable
            : target is { Targetable: true, Marked: false, AnyIcon: false };

    private static QuestStep Fight(uint dataId, Vector3 position, uint territoryId) =>
        new(EInteractionType.Combat, dataId: null, position, territoryId)
        {
            EnemySpawnType = EEnemySpawnType.OverworldEnemies,
            KillEnemyDataIds = [dataId],
        };

    // Like the craft and gather steps in hand-written paths: no place, the step finds its own.
    private static QuestStep Obtain(ItemNeed need, EItemSource source) =>
        source == EItemSource.Craft
            ? new QuestStep(EInteractionType.Craft, dataId: null, position: null, territoryId: 0)
            {
                ItemId = need.ItemId,
                ItemCount = need.Count,
            }
            : new QuestStep(EInteractionType.Gather, dataId: null, position: null, territoryId: 0)
            {
                ItemsToGather = [new GatheredItem { ItemId = need.ItemId, ItemCount = need.Count }],
            };

    // Enemies that roam the open world are fought where they stand, not at the centre of the quest's circle.
    internal static Vector3? AtSpawn(QuestStep fight, Vector3 near, LiveState state)
    {
        if (fight.EnemySpawnType != EEnemySpawnType.OverworldEnemies || state.Spawn == null)
            return null;

        List<uint> enemies = [.. fight.KillEnemyDataIds, .. fight.ComplexCombatData.Select(x => x.DataId)];
        return state.Spawn(enemies, fight.TerritoryId, near);
    }

    // The draft knows how to use a target (item, emote, fight); the game knows which target.
    internal static QuestStep WithHint(QuestStep step, QuestSequence? draft)
    {
        if (step.InteractionType != EInteractionType.Interact || step.DataId is not { } dataId ||
            draft?.Steps.FirstOrDefault(x => x.DataId == dataId) is not { } hint ||
            hint.InteractionType is EInteractionType.Interact or EInteractionType.WalkTo)
        {
            return step;
        }

        QuestStep hinted = Copy(hint);
        hinted.Position = step.Position;
        hinted.TerritoryId = step.TerritoryId;
        return hinted;
    }

    // Talking comes first; the quest's key item is the next thing a player would try on the same target.
    internal static QuestStep WithItem(QuestStep step, LiveState state)
    {
        if (step.InteractionType != EInteractionType.Interact || !state.TryItem || state.EventItem == 0)
            return step;

        step.InteractionType = EInteractionType.UseItem;
        step.ItemId = state.EventItem;
        return step;
    }

    internal static QuestStep Copy(QuestStep step) =>
        new(step.InteractionType, step.DataId, step.Position, step.TerritoryId)
        {
            ItemId = step.ItemId,
            GroundTarget = step.GroundTarget,
            Emote = step.Emote,
            ChatMessage = step.ChatMessage,
            Action = step.Action,
            EnemySpawnType = step.EnemySpawnType,
            KillEnemyDataIds = [.. step.KillEnemyDataIds],
            ComplexCombatData = [.. step.ComplexCombatData],
            CombatItemUse = step.CombatItemUse,
        };
}

// What the planner knows about a quest without a path at the moment it picks a step.
internal sealed record LiveState(byte Sequence, IReadOnlyList<QuestObject>? Objects,
    IReadOnlyList<QuestMarker> Markers, uint TerritoryId, Vector3 Player)
{
    // The Quest sheet's targets for this sequence whose to-do isn't ticked yet.
    public IReadOnlyList<Objective> Objectives { get; init; } = [];
    public QuestSequence? Draft { get; init; }

    // Items to hand in that the player doesn't hold yet.
    public IReadOnlyList<(ItemNeed Need, EItemSource Source)> Needs { get; init; } = [];

    // A key item the quest offers to use; only tried once talking made no progress.
    public uint EventItem { get; init; }
    public bool TryItem { get; init; }

    // Where an objective stands when the game shows neither it nor a marker for it.
    public Func<uint, QuestMarker?>? Locate { get; init; }
    public Func<IReadOnlyList<uint>, uint, Vector3, Vector3?>? Spawn { get; init; }
}
