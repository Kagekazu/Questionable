using FFXIVClientStructs.FFXIV.Client.Game;
using Questionable.Controller.Steps.Movement;
using Route = System.Threading.Tasks.Task;
namespace Questionable.Controller.Steps.Interactions;

internal static class Jump
{
    internal sealed class Factory : SimpleTaskFactory
    {
        public override ITask? CreateTask(Quest quest, QuestSequence sequence, QuestStep step)
        {
            if (step.InteractionType != EInteractionType.Jump)
                return null;

            if (step.JumpDestination == null)
                throw new ArgumentException($"{nameof(step.JumpDestination)} is missing", nameof(step));

            if (step.JumpDestination.Type == EJumpType.SingleJump)
                return new SingleTask(step.DataId, step.JumpDestination, step.Comment, LeadsOn(sequence, step));

            return new RepeatedTask(step.DataId, step.JumpDestination, step.Comment);
        }
    }

    internal static bool LeadsOn(QuestSequence sequence, QuestStep step) =>
        step.JumpDestination is { } landing &&
        sequence.FindStep(sequence.Steps.IndexOf(step) + 1) is { Position: { } next } &&
        Vector3.Distance(next, landing.Position) < 3;

    internal static bool Missed(Vector3 here, Vector3 landing) =>
        landing.Y - here.Y > 2 && Vector2.Distance(new(here.X, here.Z), new(landing.X, landing.Z)) < 10;

    // No route leads back to a jump that starts where the last one lands (3288).
    internal static int ChainStart(QuestSequence sequence, int step)
    {
        while (sequence.FindStep(step) is { InteractionType: EInteractionType.Jump, Position: { } from } &&
               sequence.FindStep(step - 1) is { InteractionType: EInteractionType.Jump, JumpDestination: { } landing } &&
               Vector3.Distance(from, landing.Position) < 1)
            --step;

        return step;
    }

    internal interface IJumpTask : ITask
    {
        uint? DataId { get; }
        JumpDestination Destination { get; }
        string? Comment { get; }
    }

    internal sealed record SingleTask
    (
        uint? DataId,
        JumpDestination Destination,
        string? Comment,
        bool LeadsOn = false) : IJumpTask
    {
        public override string ToString() => $"Jump({Comment})";
    }

    internal abstract class ExecutorBase<T>
    (
        MappingTheRealmIpc mappingTheRealm,
        IObjectTable objectTable,
        ICondition condition) : TaskExecutor<T>, ITaskExecutor.IStoppable
    where T : class, IJumpTask
    {
        private DateTime _startedAt;
        private Route? _run;
        private DateTime? _movingSince;
        private bool _jumped;
        private bool _ended;

        protected MappingTheRealmIpc MappingTheRealm => mappingTheRealm;
        protected ICondition Condition => condition;
        protected Vector3? Here => objectTable[0]?.Position;

        protected override bool Start()
        {
            float stopDistance = Task.Destination.CalculateStopDistance();
            if ((objectTable[0]!.Position - Task.Destination.Position).Length() <= stopDistance)
                return false;

            _startedAt = DateTime.Now;
            _run = null;
            _movingSince = null;
            _jumped = false;
            _ended = false;
            return true;
        }

        // MappingTheRealm starts moving a moment after the call; a jump timed from the call comes too early.
        protected DateTime? MovingSince()
        {
            if (_run == null)
            {
                if (Travel.Executor.WaitsForOldRoute(mappingTheRealm.GetPathing() == true, DateTime.Now - _startedAt))
                    return null;
                _run = mappingTheRealm.MoveStraight(Task.Destination.Position);
            }

            if (_movingSince == null)
            {
                if (_run.IsFaulted)
                    throw new TaskException(_LE("MappingTheRealm couldn't start the run-up for the jump: {0}",
                        _run.Exception!.GetBaseException().Message));
                if (_run.IsCompleted || mappingTheRealm.GetMoving() == true)
                    _movingSince = DateTime.Now;
            }

            return _movingSince;
        }

        protected static unsafe bool UseJump() => ActionManager.Instance()->UseAction(ActionType.GeneralAction, 2);

        public override ETaskResult Update()
        {
            if (!_ended)
            {
                if (MovingSince() is not { } movingSince)
                    return ETaskResult.StillRunning;

                // A late jump carries the player off a ledge they already reached (3288).
                if (Here is { } here && (here - Task.Destination.Position).Length() <= Task.Destination.CalculateStopDistance())
                    mappingTheRealm.Stop();
                else if (_run is { IsCompleted: false } || movingSince.AddSeconds(1) >= DateTime.Now)
                {
                    if (!_jumped && DateTime.Now >= movingSince.AddSeconds(Task.Destination.DelaySeconds ?? 0.5f))
                    {
                        _jumped = true;
                        UseJump();
                    }

                    return ETaskResult.StillRunning;
                }

                _ended = true;
            }

            // The next jump is refused until the player lands.
            return condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61]
                ? ETaskResult.StillRunning
                : ETaskResult.TaskComplete;
        }

        public void StopNow()
        {
            _ended = true;
            mappingTheRealm.Stop();
        }

        public override bool ShouldInterruptOnDamage() => true;
    }

    internal sealed class SingleExecutor
    (
        MappingTheRealmIpc mappingTheRealm,
        IObjectTable objectTable,
        ICondition condition) : ExecutorBase<SingleTask>(mappingTheRealm, objectTable, condition)
    {
        private const int MaxRedos = 3;
        private static int _misses;
        private static DateTime _lastMiss = DateTime.MinValue;

        public override ETaskResult Update()
        {
            ETaskResult result = base.Update();
            if (result != ETaskResult.TaskComplete || !Task.LeadsOn ||
                Here is not { } here || !Missed(here, Task.Destination.Position))
                return result;

            if (DateTime.Now - _lastMiss > TimeSpan.FromMinutes(2))
                _misses = 0;
            _lastMiss = DateTime.Now;
            return ++_misses <= MaxRedos ? ETaskResult.RetryStep : result;
        }
    }

    internal sealed record RepeatedTask
    (
        uint? DataId,
        JumpDestination Destination,
        string? Comment) : IJumpTask
    {
        public override string ToString() => $"RepeatedJump({Comment})";
    }

    internal sealed class RepeatedExecutor
    (
        MappingTheRealmIpc mappingTheRealm,
        IObjectTable objectTable,
        ICondition condition)
        : ExecutorBase<RepeatedTask>(mappingTheRealm, objectTable, condition)
    {
        private readonly IObjectTable _objectTable = objectTable;
        private int _attempts;
        private DateTime? _continueAt;

        protected override bool Start()
        {
            _continueAt = null;
            return base.Start();
        }

        public override ETaskResult Update()
        {
            if (MovingSince() is not { } movingSince)
                return ETaskResult.StillRunning;

            TimeSpan delay = TimeSpan.FromSeconds(Task.Destination.DelaySeconds ?? 0.5f);
            _continueAt ??= movingSince + delay;
            if (DateTime.Now < _continueAt || Condition[ConditionFlag.Jumping])
                return ETaskResult.StillRunning;

            float stopDistance = Task.Destination.CalculateStopDistance();
            if (_objectTable[0] is not { } player)
                return ETaskResult.StillRunning;
            if ((player.Position - Task.Destination.Position).Length() <= stopDistance ||
                player.Position.Y >= Task.Destination.Position.Y - 0.5f)
            {
                MappingTheRealm.Stop();
                return ETaskResult.TaskComplete;
            }

            if (UseJump())
                ++_attempts;

            if (_attempts >= 50)
                throw new TaskException(_LE("Tried to jump too many times, didn't reach the target"));

            _continueAt = DateTime.Now + delay;
            return ETaskResult.StillRunning;
        }
    }
}
