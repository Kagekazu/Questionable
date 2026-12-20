using Lumina.Excel.Sheets;
using Questionable.AutoGen;
using ExcelQuest = Lumina.Excel.Sheets.Quest;

namespace Questionable.Domain;

[RegisterSingleton]
internal sealed class StageTargets(QuestGameData gameData, QuestUses uses)
{
    internal const uint FirstTrigger = 5_000_000;
    private const uint FirstNpc = 1_000_000;
    private const byte Bystander = 255;
    private const int MaxFlags = 8;

    internal readonly record struct Listener(byte Stage, byte Todo, uint Id, byte Use);

    internal readonly record struct Marker(byte Stage, uint Id, uint TerritoryId, Vector3 Position);

    internal IReadOnlyList<StageTarget> For(ushort questId, byte stage)
    {
        if (gameData.Quests.GetRowOrDefault(0x10000u + questId) is not { } quest)
            return [];

        if (stage == 0 || (stage == 255 && quest.TargetEnd.RowId == quest.IssuerStart.RowId))
        {
            return quest.IssuerStart.RowId != 0 && quest.IssuerLocation.ValueNullable is { Territory.RowId: > 0 } start
                ? [new(stage == 0 ? EInteractionType.AcceptQuest : EInteractionType.CompleteQuest, quest.IssuerStart.RowId,
                    start.Territory.RowId, new(start.X, start.Y, start.Z))]
                : [];
        }

        // Lumina names these columns wrong: ActorSpawnSeq is the stage, ActorDespawnSeq the to-do, QuestUInt8A what to do.
        return Read(stage, quest.TargetEnd.RowId,
            [.. quest.QuestListenerParams.Select(x => new Listener(x.ActorSpawnSeq, x.ActorDespawnSeq, x.Listener, x.QuestUInt8A))],
            [
                .. quest.TodoParams.SelectMany(x => x.ToDoLocation, (x, place) => (x.ToDoCompleteSeq, Level: place.ValueNullable))
                    .Where(x => x.Level is { Territory.RowId: > 0 })
                    .Select(x => ToMarker(x.ToDoCompleteSeq, x.Level!.Value)),
            ],
            id => [.. gameData.LevelsForObject(id).Take(2).Select(x => ToMarker(stage, x))],
            id => uses.For(questId).FirstOrDefault(x => x.Sequence == stage && x.DataId == id));
    }

    private static Marker ToMarker(byte stage, Level level) =>
        new(stage, level.Object.RowId, level.Territory.RowId, new(level.X, level.Y, level.Z));

    internal static IReadOnlyList<StageTarget> Read(byte stage, uint turnIn, IReadOnlyList<Listener> listeners,
        IReadOnlyList<Marker> markers, Func<uint, IReadOnlyList<Marker>> placements, Func<uint, Use> useOf)
    {
        List<StageTarget> targets = [];
        Marker[] stageMarkers = [.. markers.Where(x => x.Stage == stage).Distinct()];
        foreach (var target in listeners.Where(x => x.Stage == stage && x.Id != 0 && x.Todo != Bystander).GroupBy(x => x.Id))
        {
            if (target.Key is < FirstNpc or >= FirstTrigger || PlaceOf(target.Key, stageMarkers, placements) is not { } place)
                return [];

            StageTarget found = new(target.Key == turnIn && stage == 255 ? EInteractionType.CompleteQuest : EInteractionType.Interact,
                target.Key, place.TerritoryId, place.Position) { Todo = target.First().Todo };
            if (QuestUses.Kind(target.Select(x => x.Use)) != EUse.Talk)
            {
                if (found.Type == EInteractionType.CompleteQuest || useOf(target.Key) is not { DataId: not 0, Known: true } use)
                    return [];
                found = found.With(use);
            }

            targets.Add(found);
        }

        if (targets.Count > MaxFlags || (stage == 255 && targets.All(x => x.Type != EInteractionType.CompleteQuest)))
            return [];
        return targets;
    }

    private static Marker? PlaceOf(uint id, Marker[] markers, Func<uint, IReadOnlyList<Marker>> placements)
    {
        Marker[] own = [.. markers.Where(x => x.Id == id)];
        if (own.Length > 0)
        {
            // A marker without an object next to it means the NPC has moved there (5410).
            return own.Length == 1 && markers.All(x => x.Id != 0) ? own[0] : null;
        }

        return placements(id) is [var only] && (markers.Length == 0 || markers.Any(x => x.TerritoryId == only.TerritoryId)) ? only : null;
    }
}

internal readonly record struct StageTarget(EInteractionType Type, uint DataId, uint TerritoryId, Vector3 Position)
{
    public byte Todo { get; init; }
    public uint? ItemId { get; init; }
    public bool? Ground { get; init; }
    public EEmote? Emote { get; init; }
    public EAction? Action { get; init; }
    public string? SayKey { get; init; }

    internal StageTarget With(Use use) => use.Kind switch
    {
        EUse.Item => this with { Type = EInteractionType.UseItem, ItemId = use.ItemId, Ground = use.Ground ? true : null },
        EUse.Emote => this with { Type = EInteractionType.Emote, Emote = use.Emote },
        EUse.Action => this with { Type = EInteractionType.Action, Action = use.Action },
        EUse.Say => this with { Type = EInteractionType.Say, SayKey = use.SayKey },
        _ => this,
    };

    internal QuestStep ToStep() => new(Type, DataId, Position, TerritoryId)
    {
        ItemId = ItemId,
        GroundTarget = Ground,
        Emote = Emote,
        Action = Action,
        ChatMessage = SayKey == null ? null : new ChatMessage { Key = SayKey },
    };
}
