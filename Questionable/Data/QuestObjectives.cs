// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Quest = Lumina.Excel.Sheets.Quest;

namespace Questionable.Data;

// Which NPC or object each to-do of a quest is about, straight from the Quest sheet.
[RegisterSingleton]
internal sealed class QuestObjectives(IDataManager dataManager)
{
    // Listeners at or above this are areas and other triggers, not something to walk up to.
    private const uint FirstTrigger = 5_000_000;
    private const uint FirstNpc = 1_000_000;
    private const byte NoTodo = 255;

    private readonly Dictionary<ushort, IReadOnlyList<Objective>> _cache = [];
    private readonly Lock _lock = new();

    internal IReadOnlyList<Objective> For(ushort questId)
    {
        using Lock.Scope scope = _lock.EnterScope();
        if (_cache.TryGetValue(questId, out IReadOnlyList<Objective>? known))
            return known;

        Quest? quest = dataManager.GetExcelSheet<Quest>().GetRowOrDefault(0x10000u + questId);
        return _cache[questId] = quest is { } row ? Read(row) : [];
    }

    // Lumina's names are off here: ActorSpawnSeq is the sequence the row applies to, and ActorDespawnSeq is the
    // index of the to-do the listener belongs to (255 for bystanders).
    internal static IReadOnlyList<Objective> Read(Quest quest) =>
        Read(quest.QuestListenerParams.Select(x => (x.Listener, x.ActorSpawnSeq, x.ActorDespawnSeq)));

    internal static IReadOnlyList<Objective> Read(IEnumerable<(uint Listener, byte Sequence, byte Todo)> listeners) =>
    [
        .. listeners
            .Where(x => x.Listener is >= FirstNpc and < FirstTrigger && x.Todo != NoTodo)
            .Select(x => new Objective(x.Sequence, x.Todo, x.Listener))
            .Distinct(),
    ];

    // A to-do with several listeners (talk to three villagers) doesn't say which of them are done.
    internal static bool IsOnlyTarget(IReadOnlyList<Objective> objectives, Objective objective) =>
        objectives.Count(x => x.Sequence == objective.Sequence && x.Todo == objective.Todo) == 1;
}

internal readonly record struct Objective(byte Sequence, byte Todo, uint DataId);
