// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Questionable.Controller;

// Picks the next step of a quest without a path from what the game marks right now.
internal static class LivePlanner
{
    internal static QuestStep? Plan(byte sequence, IReadOnlyList<QuestObject>? objects,
        IReadOnlyList<QuestMarker> markers, uint territoryId, Vector3 player, QuestSequence? draft)
    {
        EInteractionType talk = sequence == 255 ? EInteractionType.CompleteQuest : EInteractionType.Interact;

        // Nearby objects first: they are exact, while a marker can stand for a whole area.
        // An event object that is merely targetable can belong to another part of the quest; a marked one cannot.
        if (objects?.Where(x => x.BaseId != 0 && IsActive(x))
                .OrderBy(x => x.Marked ? 0 : 1)
                .ThenBy(x => Vector3.Distance(x.Position, player))
                .Cast<QuestObject?>()
                .FirstOrDefault() is { } target)
        {
            QuestStep step = target.Kind == ObjectKind.BattleNpc
                ? Fight(target.BaseId, target.Position, territoryId)
                : new QuestStep(talk, target.BaseId, target.Position, territoryId);
            return WithHint(step, draft);
        }

        if (markers.Count == 0)
            return null;

        QuestMarker marker = markers
            .OrderBy(x => x.TerritoryId == territoryId ? 0 : 1)
            .ThenBy(x => Vector3.Distance(x.Position, player))
            .First();

        if (marker.ObjectId != 0)
            return WithHint(new QuestStep(talk, marker.ObjectId, marker.Position, marker.TerritoryId), draft);

        // An area marker: either a fight in that area, or something happens on arrival.
        if (draft?.Steps.FirstOrDefault(x => x.InteractionType == EInteractionType.Combat) is { } fight)
        {
            QuestStep step = Copy(fight);
            step.Position = marker.Position;
            step.TerritoryId = marker.TerritoryId;
            return step;
        }

        return new QuestStep(EInteractionType.WalkTo, dataId: null, marker.Position, marker.TerritoryId);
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
