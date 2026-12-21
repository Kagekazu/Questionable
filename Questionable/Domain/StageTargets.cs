using Lumina.Excel.Sheets;
using Questionable.AutoGen;
using Questionable.AutoGen.Analysis;
using ExcelQuest = Lumina.Excel.Sheets.Quest;

namespace Questionable.Domain;

[RegisterSingleton]
internal sealed class StageTargets(QuestGameData gameData, QuestUses uses)
{
    internal const uint FirstTrigger = 5_000_000;
    private const uint FirstNpc = 1_000_000;
    private const uint FirstLevel = 3_000_000;
    private const byte Bystander = 255;
    private const byte EnterArea = 10;
    private const uint DutyCleared = 5_010_000;
    private const int MaxFlags = 8;

    private readonly Dictionary<ushort, QuestScriptAnalysis> _scripts = [];
    private readonly Dictionary<ushort, IReadOnlyList<StageItem>> _handIns = [];
    private readonly Lazy<HashSet<uint>> _craftable = new(() =>
        [.. gameData.GameData.GetExcelSheet<Recipe>()!.Select(x => x.ItemResult.RowId).Where(x => x != 0)]);

    internal readonly record struct Listener(byte Stage, byte Todo, uint Id, byte Use);

    internal readonly record struct StageItem(byte Stage, uint NpcId, uint ItemId, int Count, bool HighQuality, bool Materia);

    internal readonly record struct Marker(byte Stage, uint Id, uint TerritoryId, Vector3 Position);

    private readonly Lazy<Dictionary<uint, (uint Duty, uint TerritoryId)>> _duties = new(() => gameData.GameData.GetExcelSheet<ContentFinderCondition>()!
        .Where(x => x is { ContentLinkType: 1, Content.RowId: not 0 })
        .GroupBy(x => x.Content.RowId)
        .ToDictionary(x => x.Key, x => (x.First().RowId, x.First().TerritoryType.RowId)));

    // A quest that is done on accept has no later stage.
    internal IReadOnlyList<byte> Stages(ushort questId)
    {
        if (gameData.Quests.GetRowOrDefault(0x10000u + questId) is not { } quest)
            return [];

        byte[] later = [.. quest.QuestListenerParams.Where(x => x.Listener != 0).Select(x => x.ActorSpawnSeq)
            .Concat(quest.TodoParams.Select(x => x.ToDoCompleteSeq)).Where(x => x != 0).Distinct().Order()];
        return later.Length == 0 ? [0] : [0, .. later.Where(x => x != 255), 255];
    }

    // Duties, battles and items to bring that can't be crafted need a path.
    internal bool NeedsPath(ushort questId)
    {
        if (gameData.Quests.GetRowOrDefault(0x10000u + questId) is not { } quest)
            return true;

        IReadOnlyDictionary<string, uint> symbols = QuestSymbols.From(quest).All;
        if (symbols.Keys.Any(x => x.StartsWith("QUESTBATTLE", StringComparison.Ordinal) || x.StartsWith("INSTANCEDUNGEON", StringComparison.Ordinal)))
            return true;

        IReadOnlyList<StageItem> handIns = HandInsOf(questId, quest);
        return handIns.Any(x => !CanCraft(x)) ||
            symbols.Any(x => x.Key.StartsWith("RITEM", StringComparison.Ordinal) && handIns.All(y => y.ItemId != x.Value));
    }

    internal IReadOnlyList<StageTarget> For(ushort questId, byte stage)
    {
        if (gameData.Quests.GetRowOrDefault(0x10000u + questId) is not { } quest)
            return [];

        IReadOnlyList<StageTarget> found = Targets(questId, quest, stage);
        if (found.Count == 0)
            return found;

        IReadOnlyList<StageItem> crafts = ToCraft(stage, HandInsOf(questId, quest), CanCraft);
        found = Receivers(found, crafts);
        uint zone = found[0].TerritoryId;
        return [.. Setup(quest, stage, zone), .. crafts.Select(x => Craft(x, zone)), .. found];
    }

    private IReadOnlyList<StageTarget> Targets(ushort questId, ExcelQuest quest, byte stage)
    {
        if (stage == 0 || (stage == 255 && quest.TargetEnd.RowId == quest.IssuerStart.RowId))
        {
            return quest.IssuerStart.RowId != 0 && quest.IssuerLocation.ValueNullable is { Territory.RowId: > 0 } start
                ? [new(stage == 0 ? EInteractionType.AcceptQuest : EInteractionType.CompleteQuest, quest.IssuerStart.RowId,
                    start.Territory.RowId, new(start.X, start.Y, start.Z))]
                : [];
        }

        Marker[] markers =
        [
            .. quest.TodoParams.Where(x => x.ToDoCompleteSeq == stage).SelectMany(x => x.ToDoLocation).Select(x => x.ValueNullable)
                .Where(x => x is { Territory.RowId: > 0 }).Select(x => ToMarker(stage, x!.Value)),
        ];

        // Lumina names these columns wrong: ActorSpawnSeq is the stage, ActorDespawnSeq the to-do, QuestUInt8A what to do.
        if (quest.QuestListenerParams.Any(x => x.ActorSpawnSeq == stage && x.ActorDespawnSeq != Bystander && x.Listener == DutyCleared))
            return DutyOf(quest, markers) is { } duty ? [new(EInteractionType.Duty, 0, 0, default) { Duty = duty }] : [];

        Listener[] listeners = [.. quest.QuestListenerParams.Select(x => new Listener(x.ActorSpawnSeq, x.ActorDespawnSeq, x.Listener, x.QuestUInt8A))];
        uint[] zones = [.. markers.Select(x => x.TerritoryId).Distinct()];
        Func<uint, IReadOnlyList<Marker>> placements = id =>
        {
            Marker[] levels = [.. gameData.LevelsForObject(id).Take(2).Select(x => ToMarker(stage, x))];
            // Objects placed only in the zone's layout have no Level row (1486).
            return levels.Length > 0 || zones is not [var zone] ? levels
                : [.. gameData.LayerPositions(id, zone).Take(2).Select(x => new Marker(stage, id, zone, x))];
        };
        Func<uint, Use> useOf = id => uses.For(questId).FirstOrDefault(x => x.Sequence == stage && x.DataId == id);
        IReadOnlyList<StageTarget> found = Read(stage, quest.TargetEnd.RowId, listeners, markers, placements, useOf,
            () => uses.Enemies(questId, stage));

        // For some stages the sheet lists no target, but the quest's script names one.
        return found.Count == 0 && ScriptTarget(questId, quest, stage) is { } target
            ? Read(stage, quest.TargetEnd.RowId, ScriptListeners(stage, target, listeners, useOf(target)), markers, placements, useOf, () => [])
            : found;
    }

    private bool CanCraft(StageItem item) => !item.Materia && _craftable.Value.Contains(item.ItemId);

    internal static StageTarget Craft(StageItem item, uint territoryId) => new(EInteractionType.Craft, 0, territoryId, default)
    {
        Setup = new QuestStep(EInteractionType.Craft, null, null, territoryId)
        {
            ItemId = item.ItemId,
            ItemCount = item.Count,
            ItemQuality = item.HighQuality ? EItemQuality.HQ : EItemQuality.Any,
        },
    };

    // Others listed for the same to-do only comment on the item (1491).
    internal static IReadOnlyList<StageTarget> Receivers(IReadOnlyList<StageTarget> targets, IReadOnlyList<StageItem> items) =>
        items.Count == 0 || targets.Where(x => items.Any(y => y.NpcId == x.DataId)).ToList() is not { Count: > 0 } takers ? targets
            : [.. targets.Where(x => takers.Contains(x) || takers.TrueForAll(y => y.Todo != x.Todo))];

    // An item an earlier stage already asked for is still in the bags (1487).
    internal static IReadOnlyList<StageItem> ToCraft(byte stage, IReadOnlyList<StageItem> handIns, Func<StageItem, bool> canCraft)
    {
        StageItem[] here = [.. handIns.Where(x => x.Stage == stage && !handIns.Any(y => y.Stage < stage && y.ItemId == x.ItemId))];
        return !here.All(canCraft) ? []
            : [.. here.GroupBy(x => x.ItemId).Select(x => x.First() with { Count = x.Sum(y => y.Count), HighQuality = x.Any(y => y.HighQuality) })];
    }

    private IReadOnlyList<StageItem> HandInsOf(ushort questId, ExcelQuest quest)
    {
        if (_handIns.TryGetValue(questId, out IReadOnlyList<StageItem>? handIns))
            return handIns;

        QuestSymbols symbols = QuestSymbols.From(quest);
        HashSet<uint> wanted = [.. symbols.All.Where(x => x.Key.StartsWith("RITEM", StringComparison.Ordinal)).Select(x => x.Value)];
        return _handIns[questId] = wanted.Count == 0 || gameData.LoadScript(quest, out _) is not { } script ? []
            :
            [
                .. HandIn.Read(script)
                    .Select(x => (HandIn: x, Stage: x.Sequence == null ? null : symbols.SequenceValue(x.Sequence), ItemId: symbols.Value(x.Item) ?? 0))
                    .Where(x => x.Stage != null && wanted.Contains(x.ItemId))
                    .Select(x => new StageItem(x.Stage!.Value, x.HandIn.Npc == null ? 0 : symbols.DataId(x.HandIn.Npc) ?? 0, x.ItemId, x.HandIn.Count, x.HandIn.HighQuality, x.HandIn.NeedsMateria)),
            ];
    }

    // A class unlock quest sets up the new class's gear right after it is accepted (345).
    private static StageTarget[] Setup(ExcelQuest quest, byte stage, uint territoryId) =>
        stage == 1 && quest.ClassJobUnlock.RowId != 0
            ? [.. new[] { EInteractionType.CreateGearset, EInteractionType.EquipRecommended, EInteractionType.UpdateGearset }
                .Select(x => Gear(x, territoryId))]
            : [];

    internal static StageTarget Gear(EInteractionType type, uint territoryId) => new(type, 0, territoryId, default)
    {
        Setup = new QuestStep(type, null, null, territoryId)
        {
            SkipConditions = new() { StepIf = new() { ExtraCondition = EExtraSkipCondition.NewGamePlus } },
        },
    };

    private uint? ScriptTarget(ushort questId, ExcelQuest quest, byte stage)
    {
        QuestSymbols symbols = QuestSymbols.From(quest);
        if (!_scripts.TryGetValue(questId, out QuestScriptAnalysis? script))
        {
            _scripts[questId] = script = gameData.LoadScript(quest, out _) is { } lua
                ? QuestScriptAnalysis.Analyze(lua, symbols)
                : QuestScriptAnalysis.Empty();
        }

        return script.Hints.GetValueOrDefault(stage) is { } hint
            ? QuestUses.Only(hint.TargetSymbols.Select(symbols.DataId).OfType<uint>().Where(x => x is >= FirstNpc and < FirstLevel))
            : null;
    }

    internal static Listener[] ScriptListeners(byte stage, uint target, IReadOnlyList<Listener> listeners, Use use)
    {
        Listener[] own = [.. listeners.Where(x => x.Stage == stage && x.Id == target).Select(x => x with { Todo = 0 })];
        byte code = use.Kind switch
        {
            EUse.Item => 8,
            EUse.Emote => 2,
            EUse.Action => 18,
            EUse.Say => 23,
            _ => 1,
        };
        return [.. listeners.Where(x => x.Stage != stage), .. own.Length > 0 ? own : [new Listener(stage, 0, target, code)]];
    }

    private uint? DutyOf(ExcelQuest quest, Marker[] markers)
    {
        (uint Duty, uint TerritoryId)[] duties =
        [
            .. QuestSymbols.From(quest).All.Where(x => x.Key.StartsWith("INSTANCEDUNGEON", StringComparison.Ordinal))
                .Select(x => _duties.Value.TryGetValue(x.Value, out var duty) ? duty : default).Where(x => x.Duty != 0).Distinct(),
        ];
        return PickDuty(duties, markers);
    }

    // With several duties in a quest, the stage's objective lies inside its own one (4522).
    internal static uint? PickDuty(IReadOnlyList<(uint Duty, uint TerritoryId)> duties, IReadOnlyList<Marker> markers) =>
        duties.Count == 1 ? duties[0].Duty
            : duties.Where(x => markers.Any(m => m.TerritoryId == x.TerritoryId)).ToList() is [var one] ? one.Duty : null;

    private static Marker ToMarker(byte stage, Level level) =>
        new(stage, level.Object.RowId, level.Territory.RowId, new(level.X, level.Y, level.Z));

    internal static IReadOnlyList<StageTarget> Read(byte stage, uint turnIn, IReadOnlyList<Listener> listeners,
        IReadOnlyList<Marker> markers, Func<uint, IReadOnlyList<Marker>> placements, Func<uint, Use> useOf,
        Func<IReadOnlyList<uint>> enemiesOf)
    {
        Listener[] here = [.. listeners.Where(x => x.Stage == stage && x.Id != 0)];
        Marker[] stageMarkers = [.. markers.Where(x => x.Stage == stage).Distinct()];
        IReadOnlyList<uint> enemies = stage != 255 && here.Any(x => IsEnemy(x.Id)) && !IsAmbush(here) ? enemiesOf() : [];
        Listener[] wanted = [.. here.Where(x => x.Todo != Bystander)];
        Listener[] objects = [.. wanted.Where(x => enemies.Count == 0 || !IsEnemy(x.Id))];
        if (wanted.Length > 0 && objects.All(x => x.Id >= FirstTrigger))
            return Area(objects, stageMarkers, enemies) is { } area ? [area] : [];

        List<StageTarget> targets = [];
        foreach (var target in objects.GroupBy(x => x.Id))
        {
            if (target.Key is < FirstNpc or >= FirstLevel || PlaceOf(target.Key, stageMarkers, placements) is not { } place)
                return [];

            StageTarget found = new(target.Key == turnIn && stage == 255 ? EInteractionType.CompleteQuest : EInteractionType.Interact,
                target.Key, place.TerritoryId, place.Position) { Todo = target.First().Todo };
            if (QuestUses.Kind(target.Select(x => x.Use)) != EUse.Talk)
            {
                if (found.Type == EInteractionType.CompleteQuest || useOf(target.Key) is not { DataId: not 0, Known: true } use)
                    return [];
                found = found.With(use);
            }

            targets.Add(enemies.Count > 0 ? found.Fight(enemies) : found);
        }

        if (targets.Count > MaxFlags || (stage == 255 && targets.TrueForAll(x => x.Type != EInteractionType.CompleteQuest)))
            return [];
        return targets;
    }

    // Enemies that jump out on the way to the stage's target aren't part of it; the interaction fights them off (939).
    private static bool IsAmbush(Listener[] here) =>
        here.Any(x => x.Id >= FirstTrigger) &&
        here.Where(x => IsEnemy(x.Id) || x.Id >= FirstTrigger).All(x => x.Todo == Bystander) &&
        here.Any(x => x is { Todo: not Bystander, Id: >= FirstNpc and < FirstLevel });

    private static bool IsEnemy(uint id) => id is < FirstNpc or (>= FirstLevel and < FirstTrigger);

    private static StageTarget? Area(Listener[] triggers, Marker[] markers, IReadOnlyList<uint> enemies)
    {
        if (markers is not [var place] || triggers.DistinctBy(x => x.Id).Count() > 1 || (enemies.Count == 0 && triggers.Any(x => x.Use != EnterArea)))
            return null;

        StageTarget area = new(EInteractionType.WalkTo, 0, place.TerritoryId, place.Position);
        return enemies.Count == 0 ? area : area with
        {
            Type = EInteractionType.Combat,
            Spawn = triggers.Length > 0 ? EEnemySpawnType.AutoOnEnterArea : EEnemySpawnType.OverworldEnemies,
            Enemies = enemies,
        };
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
    public EEnemySpawnType? Spawn { get; init; }
    public IReadOnlyList<uint>? Enemies { get; init; }
    public uint? Duty { get; init; }
    public QuestStep? Setup { get; init; }

    internal StageTarget With(Use use) => use.Kind switch
    {
        EUse.Item => this with { Type = EInteractionType.UseItem, ItemId = use.ItemId, Ground = use.Ground ? true : null },
        EUse.Emote => this with { Type = EInteractionType.Emote, Emote = use.Emote },
        EUse.Action => this with { Type = EInteractionType.Action, Action = use.Action },
        EUse.Say => this with { Type = EInteractionType.Say, SayKey = use.SayKey },
        _ => this,
    };

    internal StageTarget Fight(IReadOnlyList<uint> enemies) => this with
    {
        Type = EInteractionType.Combat,
        Spawn = Type switch
        {
            EInteractionType.UseItem => EEnemySpawnType.AfterItemUse,
            EInteractionType.Emote => EEnemySpawnType.AfterEmote,
            EInteractionType.Action => EEnemySpawnType.AfterAction,
            _ => EEnemySpawnType.AfterInteraction,
        },
        Enemies = enemies,
    };

    internal QuestStep ToStep() => new(Type, DataId == 0 ? null : DataId, Duty == null ? Position : null, TerritoryId)
    {
        ItemId = ItemId,
        GroundTarget = Ground,
        Emote = Emote,
        Action = Action,
        ChatMessage = SayKey == null ? null : new ChatMessage { Key = SayKey },
        EnemySpawnType = Spawn,
        KillEnemyDataIds = [.. Enemies ?? []],
        DutyOptions = Duty is { } duty ? new DutyOptions { ContentFinderConditionId = duty, Enabled = true } : null,
    };
}
