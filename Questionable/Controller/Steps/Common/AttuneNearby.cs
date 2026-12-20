using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Questionable.Controller.Steps.Interactions;
using Questionable.Controller.Steps.Movement;

namespace Questionable.Controller.Steps.Common;

internal static class AttuneNearby
{
    internal const float Range = 50;
    private const int PorterLevel = 10;
    private static readonly TimeSpan SkipAfterFailure = TimeSpan.FromMinutes(30);
    private static readonly Dictionary<uint, DateTime> Failed = [];
    
    internal enum EKind : byte
    {
        Aetheryte = 0,
        AethernetShard = 1,
        AetherCurrent = 2,
        Porter = 3,
    }

    internal readonly record struct Spot(EKind Kind, uint DataId, uint UnlockId, Vector3 Position);

    // Steps that follow or wait for someone, or hand over control, must not walk off.
    internal static bool Allowed(QuestSequence sequence, QuestStep step) =>
        !Travel.Follows(step) && !Travel.Escorts(sequence) && step.InteractionType is not (EInteractionType.WalkTo or
            EInteractionType.Jump or EInteractionType.WaitForNpcAtPosition or EInteractionType.WaitForObjectAtPosition or
            EInteractionType.WaitForManualProgress or EInteractionType.Instruction or EInteractionType.Snipe or EInteractionType.Duty or
            EInteractionType.SinglePlayerDuty or EInteractionType.Dive or EInteractionType.AttuneAetheryte or
            EInteractionType.AttuneAethernetShard or EInteractionType.AttuneAetherCurrent or EInteractionType.UnlockTaxiStand);

    internal static List<Spot> Missing(
        IEnumerable<(byte Kind, uint DataId, uint UnlockId, Vector3 Position, bool Unlocked, bool Available)> unlocks,
        bool withCurrents, bool withPorters, Func<uint, bool> skipped) =>
    [
        .. unlocks.Where(x => !x.Unlocked && x.Available && Enum.IsDefined((EKind)x.Kind) && !skipped(x.DataId))
            .Select(x => new Spot((EKind)x.Kind, x.DataId, x.UnlockId, x.Position))
            .Where(x => (withCurrents || x.Kind != EKind.AetherCurrent) && (withPorters || x.Kind != EKind.Porter) &&
                        (x.Kind is not (EKind.Aetheryte or EKind.AethernetShard) || Enum.IsDefined((EAetheryteLocation)x.DataId))),
    ];

    internal static List<Spot> Pick(IEnumerable<Spot> missing, Vector3 player) =>
    [
        .. missing.Where(x => Vector3.Distance(x.Position, player) <= Range)
            .OrderBy(x => Vector3.Distance(x.Position, player))
            .DistinctBy(x => x.DataId),
    ];

    // On arrival in a zone the paths attuned the aetheryte and porter the quest needs next, however far.
    internal static IEnumerable<Spot> OnArrival(IEnumerable<Spot> missing, Vector3 target) =>
        missing.Where(x => x.Kind is EKind.Aetheryte or EKind.Porter)
            .OrderBy(x => Vector3.Distance(x.Position, target))
            .DistinctBy(x => x.Kind);

    internal static bool IsSkipped(uint dataId, DateTime now) => Failed.TryGetValue(dataId, out DateTime until) && now < until;

    private static unsafe int PlayerLevel() => PlayerState.Instance()->CurrentLevel;

    internal sealed class Factory(
        IObjectTable objectTable,
        IClientState clientState,
        ICondition condition,
        Configuration configuration,
        GameFunctions gameFunctions,
        TerritoryData territoryData,
        MappingTheRealmIpc mappingTheRealm,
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

            bool withCurrents = !configuration.Advanced.SkipAetherCurrents, withPorters = PlayerLevel() >= PorterLevel;
            List<Spot> MissingIn(uint territoryId) =>
                Missing(mappingTheRealm.GetUnlocks(territoryId), withCurrents, withPorters, x => IsSkipped(x, DateTime.Now));

            List<(uint Zone, Spot Spot)> spots = [.. Pick(MissingIn(zone), player.Position).Select(x => (zone, x))];
            if (arrived && step.Position is { } target)
                spots.AddRange(OnArrival(MissingIn(step.TerritoryId), target).Where(x => spots.TrueForAll(y => y.Spot.DataId != x.DataId))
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
                        EKind.AetherCurrent => new AetherCurrent.Attune(x.DataId, x.UnlockId),
                        _ => new Interact.Task(x.DataId, null, EInteractionType.UnlockTaxiStand, SkipMarkerCheck: true, TaxiStandId: x.UnlockId),
                    },
                ] : []),
                new Done([.. spots.Select(x => x.Spot.DataId)]),
            ];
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
