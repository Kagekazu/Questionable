using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Questionable.Controller.Steps.Interactions;
using Questionable.Controller.Steps.Movement;

namespace Questionable.Controller.Steps.Common;

// Attunes what the player passes instead of path steps; once MappingTheRealm lists unlocks over IPC, Pick's input can come from there.
internal static class AttuneNearby
{
    internal const float Range = 50;
    private const int PorterLevel = 10;
    private static readonly TimeSpan SkipAfterFailure = TimeSpan.FromMinutes(30);
    private static readonly Dictionary<uint, DateTime> Failed = [];

    internal enum EKind
    {
        Aetheryte,
        AethernetShard,
        AetherCurrent,
        Porter,
    }

    internal readonly record struct Seen(ObjectKind Kind, uint BaseId, Vector3 Position, bool Targetable);

    internal readonly record struct Spot(EKind Kind, uint DataId, uint? UnlockId, Vector3 Position);

    internal sealed record Lookup(
        Func<uint, bool> AetheryteUnlocked,
        Func<uint, uint?> CurrentOf,
        Func<uint, bool> CurrentUnlocked,
        Func<uint, uint?> StandOf,
        Func<uint, bool> StandUnlocked,
        bool WithCurrents,
        bool WithPorters);

    // Steps that follow or wait for someone, or hand over control, must not walk off.
    internal static bool Allowed(QuestSequence sequence, QuestStep step) =>
        !Travel.Follows(step) && !Travel.Escorts(sequence) && step.InteractionType is not (EInteractionType.WalkTo or
            EInteractionType.Jump or EInteractionType.WaitForNpcAtPosition or EInteractionType.WaitForObjectAtPosition or
            EInteractionType.WaitForManualProgress or EInteractionType.Instruction or EInteractionType.Snipe or EInteractionType.Duty or
            EInteractionType.SinglePlayerDuty or EInteractionType.Dive or EInteractionType.AttuneAetheryte or
            EInteractionType.AttuneAethernetShard or EInteractionType.AttuneAetherCurrent or EInteractionType.UnlockTaxiStand);

    internal static List<Spot> Pick(IEnumerable<Seen> objects, Vector3 player, Lookup lookup, Func<uint, bool> skipped) =>
    [
        .. objects.Where(x => x.Targetable && Vector3.Distance(x.Position, player) <= Range && !skipped(x.BaseId))
            .Select(x => Classify(x, lookup))
            .OfType<Spot>()
            .DistinctBy(x => x.DataId)
            .OrderBy(x => Vector3.Distance(x.Position, player)),
    ];

    private static Spot? Classify(Seen x, Lookup lookup) => x.Kind switch
    {
        ObjectKind.Aetheryte when Enum.IsDefined((EAetheryteLocation)x.BaseId) && !lookup.AetheryteUnlocked(x.BaseId) =>
            new Spot(((EAetheryteLocation)x.BaseId).IsAethernetShard() ? EKind.AethernetShard : EKind.Aetheryte, x.BaseId, null, x.Position),
        ObjectKind.EventObj when lookup.WithCurrents && lookup.CurrentOf(x.BaseId) is { } current && !lookup.CurrentUnlocked(current) =>
            new Spot(EKind.AetherCurrent, x.BaseId, current, x.Position),
        ObjectKind.EventNpc or ObjectKind.EventObj when lookup.WithPorters && lookup.StandOf(x.BaseId) is { } stand && !lookup.StandUnlocked(stand) =>
            new Spot(EKind.Porter, x.BaseId, stand, x.Position),
        _ => null,
    };

    // On arrival in a zone the paths attune the aetheryte and porter the quest needs next, however far.
    internal static uint? Nearest(IEnumerable<(uint Id, Vector3 Position)> candidates, Vector3 target, Func<uint, bool> missing) =>
        candidates.Where(x => missing(x.Id)).OrderBy(x => Vector3.Distance(x.Position, target)).Select(x => (uint?)x.Id).FirstOrDefault();

    internal static bool IsSkipped(uint dataId, DateTime now) => Failed.TryGetValue(dataId, out DateTime until) && now < until;

    private static unsafe bool IsStandUnlocked(uint stand) => UIState.Instance()->IsChocoboTaxiStandUnlocked(stand);

    private static unsafe int PlayerLevel() => PlayerState.Instance()->CurrentLevel;

    internal sealed class Factory(
        IObjectTable objectTable,
        IClientState clientState,
        ICondition condition,
        Configuration configuration,
        AetheryteFunctions aetheryteFunctions,
        GameFunctions gameFunctions,
        TerritoryData territoryData,
        UnlockData unlockData,
        ILogger<Factory> logger) : ITaskFactory
    {
        private uint _lastZone;

        public IEnumerable<ITask> CreateAllTasks(Quest quest, QuestSequence sequence, QuestStep step)
        {
            uint zone = clientState.TerritoryType;
            bool arrived = step.TerritoryId != 0 && step.TerritoryId != _lastZone;
            if (step.TerritoryId != 0)
                _lastZone = step.TerritoryId;
            if (!Allowed(sequence, step) || objectTable[0] is not { } player || condition[ConditionFlag.InCombat] ||
                territoryData.IsDutyInstance(zone) || gameFunctions.IsQuestMount(GameFunctions.GetMountId()) ||
                gameFunctions.IsMountOrSprintBlocked())
                return [];

            Lookup lookup = new(x => aetheryteFunctions.IsAetheryteUnlocked((EAetheryteLocation)x), unlockData.CurrentOf,
                gameFunctions.IsAetherCurrentUnlocked, unlockData.TaxiStandOf, IsStandUnlocked,
                !configuration.Advanced.SkipAetherCurrents, PlayerLevel() >= PorterLevel);
            List<(uint Zone, Spot Spot)> spots = [.. Pick(objectTable.Select(x => new Seen(x.ObjectKind, x.BaseId, x.Position, x.IsTargetable)),
                player.Position, lookup, x => IsSkipped(x, DateTime.Now)).Select(x => (zone, x))];
            if (arrived && step.Position is { } target)
                spots.AddRange(OnArrival(step.TerritoryId, target, lookup).Where(x => spots.TrueForAll(y => y.Spot.DataId != x.DataId))
                    .Select(x => (step.TerritoryId, x)));
            if (spots.Count == 0)
                return [];

            logger.LogInformation("Attuning {Count} on the way: {Spots}", spots.Count, string.Join(", ", spots.Select(x => $"{x.Spot.Kind} {x.Spot.DataId}")));
            return
            [
                .. spots.SelectMany(z => z.Spot is var x ? (ITask[])
                [
                    new Travel.Task(z.Zone, x.Position, x.DataId),
                    x.Kind switch
                    {
                        EKind.Aetheryte => new Aetheryte.Attune((EAetheryteLocation)x.DataId, null),
                        EKind.AethernetShard => new AethernetShard.Attune((EAetheryteLocation)x.DataId),
                        EKind.AetherCurrent => new AetherCurrent.Attune(x.DataId, x.UnlockId!.Value),
                        _ => new Interact.Task(x.DataId, null, EInteractionType.UnlockTaxiStand, SkipMarkerCheck: true, TaxiStandId: x.UnlockId),
                    },
                ] : []),
                new Done([.. spots.Select(x => x.Spot.DataId)]),
            ];
        }

        private IEnumerable<Spot> OnArrival(uint zone, Vector3 target, Lookup lookup)
        {
            List<(uint Id, Vector3 Position)> aetherytes = [.. unlockData.AetherytesIn(zone)];
            if (Nearest(aetherytes, target, x => !lookup.AetheryteUnlocked(x) && !IsSkipped(x, DateTime.Now)) is { } aetheryte)
                yield return new Spot(EKind.Aetheryte, aetheryte, null, aetherytes.First(x => x.Id == aetheryte).Position);

            IReadOnlyList<(uint Id, Vector3 Position)> porters = lookup.WithPorters ? unlockData.PortersIn(zone) : [];
            if (Nearest(porters, target, x => lookup.StandOf(x) is { } stand && !lookup.StandUnlocked(stand) && !IsSkipped(x, DateTime.Now)) is { } porter)
                yield return new Spot(EKind.Porter, porter, lookup.StandOf(porter), porters.First(x => x.Id == porter).Position);
        }
    }

    internal sealed record Done(uint[] DataIds) : IOptionalGroupEnd
    {
        public bool RetryStep => true;

        public void OnFailed(Exception exception)
        {
            foreach (uint id in DataIds)
                Failed[id] = DateTime.Now + SkipAfterFailure;
            Svc.Log.Warning(exception, "Attuning nearby failed; skipping these for {Minutes} minutes", SkipAfterFailure.TotalMinutes);
        }

        public override string ToString() => "AttuneNearbyDone";
    }

    internal sealed class DoneExecutor : TaskExecutor<Done>
    {
        protected override bool Start() => true;
        public override ETaskResult Update() => ETaskResult.TaskComplete;
        public override bool ShouldInterruptOnDamage() => false;
    }
}
