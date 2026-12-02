// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons.ExcelServices;
using Questionable.AutoGen;
using Questionable.AutoGen.Generation;
using Level = Lumina.Excel.Sheets.Level;
using QuestProgress = Questionable.Controller.QuestController.QuestProgress;

namespace Questionable.Controller;

// Quests without a path, run from the game's own quest markers (experimental).
[RegisterSingleton]
internal sealed class LiveQuests(
    Configuration configuration,
    QuestData questData,
    IQuestMarks marks,
    QuestObjectives objectives,
    QuestItems items,
    EnemySpawns spawns,
    QuestGameData gameData,
    QuestPathGeneratorFactory drafts,
    IClientState clientState,
    IObjectTable objectTable,
    IChatGui chatGui,
    ILogger<LiveQuests> logger)
{
    private readonly Dictionary<ElementId, Entry> _entries = [];
    private readonly Lock _lock = new();

    internal bool Enabled => configuration.Advanced.FollowQuestMarkers;

    // Only accepted quests: marker mode never goes out to pick up quests it has no path for.
    internal bool TryGet(ElementId id, [NotNullWhen(true)] out Quest? quest)
    {
        quest = null;
        if (!Enabled || id is not QuestId questId)
            return false;

        using Lock.Scope scope = _lock.EnterScope();
        if (marks.Progress(questId.Value) == null)
        {
            // A repeatable quest taken again starts over.
            _entries.Remove(id);
            return false;
        }

        if (_entries.TryGetValue(id, out Entry? entry))
        {
            quest = entry.Quest;
            return true;
        }

        if (!questData.TryGetQuestInfo(id, out IQuestInfo? info))
            return false;

        QuestRoot root = new()
        {
            Author = ["live"],
            Comment = "Run from the game's quest markers, without a path.",
            QuestSequence = [new() { Sequence = 0 }, new() { Sequence = 255 }],
        };
        ImplicitSteps.Fill(root, info);

        quest = new Quest { Id = id, Root = root, Info = info, Source = Quest.ESource.Live };
        _entries[id] = new Entry(quest, TurnInFixed: root.QuestSequence[^1].Steps.Count > 0);
        logger.LogInformation("Running {QuestId} ({Name}) from quest markers", id, info.Name);
        return true;
    }

    // Sequences are made as the game reaches them, so an unknown one never stops the run.
    internal static void AddSequence(QuestProgress progress)
    {
        if (progress.Quest.Source != Quest.ESource.Live || progress.FindSequence() != null)
            return;

        List<QuestSequence> sequences = progress.Quest.Root.QuestSequence;
        sequences.Add(new QuestSequence { Sequence = progress.Sequence });
        sequences.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
    }

    // The game needs a moment after a step to update its markers.
    internal bool ShouldReplan(QuestProgress progress, bool idle) =>
        idle && Find(progress) is { } entry && progress.Sequence != 0 &&
        !(progress.Sequence == 255 && entry.TurnInFixed) &&
        progress.FindSequence() is { } sequence &&
        (sequence.Steps.Count == 0 || progress.Step == QuestStepPlanner.CompletedStep) &&
        !LiveRun.IsSettling(progress.StepProgress.StartedAt, DateTime.Now) &&
        entry.Run.CanReplan(DateTime.Now);

    internal ELivePlan Plan(QuestProgress progress)
    {
        if (Find(progress) is not { } entry || progress.Quest.Id is not QuestId questId)
            return ELivePlan.NotLive;

        byte number = progress.Sequence;
        if (number == 0 || (number == 255 && entry.TurnInFixed))
            return ELivePlan.Planned;

        // A finished step asks for the next one at once, before the game has updated its markers.
        if (progress.Step == QuestStepPlanner.CompletedStep &&
            LiveRun.IsSettling(progress.StepProgress.StartedAt, DateTime.Now))
            return ELivePlan.Waiting;

        AddSequence(progress);
        QuestSequence sequence = progress.FindSequence()!;
        // Reading the quest's script takes a moment, so only quests that actually run get a draft.
        if (!entry.HasDraft)
        {
            entry.Draft = Draft(questId);
            entry.HasDraft = true;
        }

        QuestSequence? draft = entry.Draft?.QuestSequence.FirstOrDefault(x => x.Sequence == number);

        // What a failed hand-over asked for comes on top of what the sheets list for the quest.
        Job job = (Job)((objectTable[0] as IPlayerCharacter)?.ClassJob.RowId ?? 0);
        entry.TradeNeeds = QuestItems.Missing(entry.TradeNeeds, marks.ItemCount);
        if (entry.TradeNeeds.Where(x => items.Source(x.ItemId) == EItemSource.Unknown).ToList() is { Count: > 0 } blocked)
        {
            chatGui.PrintError(
                _LF("'{0}' needs {1} handed over, and Questionable can't craft or gather that. Get it and start again.",
                    progress.Quest.Info.Name,
                    string.Join(", ", blocked.Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Count}x {items.Name(x.ItemId)}")))),
                CommandHandler.MessageTag, CommandHandler.TagColor);
            sequence.Steps.Clear();
            progress.SetStep(0);
            return ELivePlan.Stuck;
        }

        uint eventItem = marks.EventItem(questId.Value);
        List<Objective> open =
        [
            .. objectives.For(questId.Value)
                .Where(x => x.Sequence == number && !marks.IsTodoDone(questId.Value, x.Todo)),
        ];
        HashSet<uint> targets = [.. open.Select(x => x.DataId)];
        LiveState state = new(number, marks.Objects(questId.Value), marks.Markers(questId.Value),
            clientState.TerritoryType, objectTable[0]?.Position ?? Vector3.Zero)
        {
            Draft = draft,
            Objectives = open,
            Needs =
            [
                .. QuestItems.Missing([.. items.For(questId.Value, job, number, targets), .. entry.TradeNeeds],
                        marks.ItemCount)
                    .Select(x => (x, items.Source(x.ItemId))),
            ],
            EventItem = eventItem != 0 && marks.ItemCount(eventItem) > 0 ? eventItem : 0,
            TryItem = entry.Run.Repeats >= 1,
            Locate = Locate,
            Spawn = spawns.Nearest,
        };

        QuestStep? step = LivePlanner.Plan(state);
        bool marked = step != null;
        if (step == null && entry.Run.EmptyPlans >= LiveRun.DraftAfter && draft?.Steps.Count > 0)
        {
            logger.LogInformation("No quest markers for {QuestId} sequence {Sequence}, trying the draft step", questId, number);
            step = LivePlanner.Copy(draft.Steps[0]);
            if (step.Position is { } spot && LivePlanner.AtSpawn(step, spot, state) is { } spawn)
                step.Position = spawn;
        }

        string progressKey = marks.Progress(questId.Value) ?? "-";
        string? targetKey = step == null ? null : LiveRun.Key(number, step);

        sequence.Steps.Clear();
        if (step != null)
        {
            step.Comment = "live";
            sequence.Steps.Add(step);
        }

        progress.SetStep(0);
        ELivePlan result = entry.Run.Record(targetKey, marked, progressKey, DateTime.Now);
        if (result == ELivePlan.Stuck)
        {
            sequence.Steps.Clear();
            chatGui.PrintError(
                _LF("'{0}' has no path, and following its quest markers made no progress. Finish this part manually.",
                    progress.Quest.Info.Name),
                CommandHandler.MessageTag, CommandHandler.TagColor);
        }
        else
        {
            logger.LogInformation("Live step for {QuestId} sequence {Sequence}: {Step}", questId, number,
                step == null ? "none, waiting for markers" : targetKey);
        }

        return result;
    }

    // TextAdvance hands over what the player holds; a request it can't fill would sit open until the run stalls.
    internal void WatchTrade(QuestProgress progress)
    {
        if (Find(progress) is not { } entry)
            return;

        if (marks.Trade() is not { } trade)
        {
            entry.TradeSeenAt = null;
            return;
        }

        entry.TradeSeenAt ??= DateTime.Now;
        if (trade.CanSatisfy || trade.Items.Count == 0 || DateTime.Now - entry.TradeSeenAt < LiveRun.TradeWait)
            return;

        logger.LogInformation("{QuestId} asks for {Items}, which the player doesn't hold; closing the request",
            progress.Quest.Id, string.Join(", ", trade.Items.Select(x => $"{x.Count}x {x.ItemId}")));
        entry.TradeNeeds = trade.Items;
        entry.TradeSeenAt = null;
        marks.CancelTrade();
    }

    private QuestMarker? Locate(uint dataId)
    {
        Level? level = gameData.LevelsForObject(dataId)
            .OrderBy(x => x.Territory.RowId == clientState.TerritoryType ? 0 : 1)
            .Cast<Level?>()
            .FirstOrDefault();
        return level is { } found
            ? new QuestMarker(found.RowId, dataId, found.Territory.RowId, new Vector3(found.X, found.Y, found.Z), 0)
            : null;
    }

    private Entry? Find(QuestProgress progress)
    {
        if (progress.Quest.Source != Quest.ESource.Live)
            return null;

        using Lock.Scope scope = _lock.EnterScope();
        return _entries.TryGetValue(progress.Quest.Id, out Entry? entry) ? entry : null;
    }

    private QuestRoot? Draft(QuestId questId)
    {
        try
        {
            return drafts.GenerateById(questId.Value, "live")?.Root;
        }
#pragma warning disable CA1031
        catch (Exception e)
        {
            logger.LogWarning(e, "No draft for {QuestId}, following markers only", questId);
            return null;
        }
#pragma warning restore CA1031
    }

    private sealed record Entry(Quest Quest, bool TurnInFixed)
    {
        public LiveRun Run { get; } = new();
        public QuestRoot? Draft { get; set; }
        public bool HasDraft { get; set; }
        public IReadOnlyList<ItemNeed> TradeNeeds { get; set; } = [];
        public DateTime? TradeSeenAt { get; set; }
    }
}

// Replan timing and stuck detection for one live quest.
internal sealed class LiveRun
{
    internal static readonly TimeSpan ReplanDelay = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan TradeWait = TimeSpan.FromSeconds(1.5);
    internal const int MaxRepeats = 3;
    internal const int DraftAfter = 5;
    internal const int MaxEmpty = 15;

    private string? _target;
    private string? _progress;
    private DateTime _plannedAt = DateTime.MinValue;

    internal int Repeats { get; private set; }
    internal int EmptyPlans { get; private set; }

    internal bool CanReplan(DateTime now) => now - _plannedAt >= ReplanDelay;

    internal static bool IsSettling(DateTime stepChangedAt, DateTime now) => now - stepChangedAt < Settle;

    // Targets that move (a patrolling NPC, an enemy) must still count as the same target, and so must a target
    // that is first talked to and then tried with the quest's key item.
    internal static string Key(byte sequence, QuestStep step) =>
        step.DataId is { } dataId
            ? string.Create(CultureInfo.InvariantCulture, $"{sequence}:{dataId}")
            : step.KillEnemyDataIds.Count > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{sequence}:{step.InteractionType}:{string.Join(',', step.KillEnemyDataIds)}")
                : step.InteractionType is EInteractionType.Craft or EInteractionType.Gather
                    ? string.Create(CultureInfo.InvariantCulture, $"{sequence}:{step.InteractionType}:{step.ItemId}:{string.Join(',', step.ItemsToGather.Select(x => x.ItemId))}")
                    : string.Create(CultureInfo.InvariantCulture, $"{sequence}:{step.InteractionType}:{step.Position}");

    // The same target again, or no marker at all, while the game's progress hasn't moved means the plan does nothing.
    internal ELivePlan Record(string? target, bool marked, string progress, DateTime now)
    {
        _plannedAt = now;
        bool moved = progress != _progress;
        _progress = progress;
        if (moved)
            EmptyPlans = Repeats = 0;

        EmptyPlans = marked ? 0 : EmptyPlans + 1;
        Repeats = target != null && target == _target && !moved ? Repeats + 1 : 0;
        _target = target;

        if (Repeats >= MaxRepeats || EmptyPlans >= MaxEmpty)
        {
            // A restart by the player gets a fresh set of tries.
            EmptyPlans = Repeats = 0;
            _target = null;
            return ELivePlan.Stuck;
        }

        return target == null ? ELivePlan.Waiting : ELivePlan.Planned;
    }
}

internal enum ELivePlan
{
    NotLive,
    Planned,
    Waiting,
    Stuck,
}
