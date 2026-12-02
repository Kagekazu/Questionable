// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Questionable.AutoGen.Generation;
using QuestProgress = Questionable.Controller.QuestController.QuestProgress;

namespace Questionable.Controller;

// Quests without a path, run from the game's own quest markers (experimental).
[RegisterSingleton]
internal sealed class LiveQuests(
    Configuration configuration,
    QuestData questData,
    IQuestMarks marks,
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

        QuestStep? step = LivePlanner.Plan(number, marks.Objects(questId.Value), marks.Markers(questId.Value),
            clientState.TerritoryType, objectTable[0]?.Position ?? Vector3.Zero, draft);
        bool marked = step != null;
        if (step == null && entry.Run.EmptyPlans >= LiveRun.DraftAfter && draft?.Steps.Count > 0)
        {
            logger.LogInformation("No quest markers for {QuestId} sequence {Sequence}, trying the draft step", questId, number);
            step = LivePlanner.Copy(draft.Steps[0]);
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
    }
}

// Replan timing and stuck detection for one live quest.
internal sealed class LiveRun
{
    internal static readonly TimeSpan ReplanDelay = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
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

    // Targets that move (a patrolling NPC, an enemy) must still count as the same target.
    internal static string Key(byte sequence, QuestStep step) =>
        step.DataId is { } dataId
            ? string.Create(CultureInfo.InvariantCulture, $"{sequence}:{step.InteractionType}:{dataId}")
            : step.KillEnemyDataIds.Count > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{sequence}:{step.InteractionType}:{string.Join(',', step.KillEnemyDataIds)}")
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
