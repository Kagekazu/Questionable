// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using System.Numerics;
using Questionable.Controller;
using Questionable.Model.Questing;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class LiveRunTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SameTarget_GetsStuck()
    {
        LiveRun run = new();

        Assert.Equal(ELivePlan.Planned, run.Record("npc", marked: true, "1:0", Start));
        for (int i = 1; i < LiveRun.MaxRepeats; i++)
            Assert.Equal(ELivePlan.Planned, run.Record("npc", marked: true, "1:0", Start));
        Assert.Equal(ELivePlan.Stuck, run.Record("npc", marked: true, "1:0", Start));
    }

    [Fact]
    public void Progress_ClearsRepeats()
    {
        LiveRun run = new();

        // Three talks to the same NPC are fine while the game counts each one.
        for (int i = 0; i < LiveRun.MaxRepeats * 3; i++)
            Assert.Equal(ELivePlan.Planned, run.Record("npc", marked: true, "1:" + new string('x', i), Start));
    }

    [Fact]
    public void OtherTarget_ClearsRepeats()
    {
        LiveRun run = new();

        for (int i = 0; i < LiveRun.MaxRepeats * 3; i++)
            Assert.Equal(ELivePlan.Planned, run.Record(i % 2 == 0 ? "a" : "b", marked: true, "1:0", Start));
    }

    [Fact]
    public void NoMarkers_WaitsThenStuck()
    {
        LiveRun run = new();

        for (int i = 1; i < LiveRun.MaxEmpty; i++)
            Assert.Equal(ELivePlan.Waiting, run.Record(null, marked: false, "1:0", Start));
        Assert.Equal(ELivePlan.Stuck, run.Record(null, marked: false, "1:0", Start));
    }

    [Fact]
    public void DraftSteps_CountAsUnmarked()
    {
        LiveRun run = new();
        for (int i = 0; i < LiveRun.DraftAfter; i++)
            run.Record(null, marked: false, "1:0", Start);

        // The draft fallback alternates with empty plans, so neither counter alone would catch it.
        ELivePlan result = ELivePlan.Planned;
        for (int i = LiveRun.DraftAfter; i < LiveRun.MaxEmpty && result != ELivePlan.Stuck; i++)
            result = run.Record(i % 2 == 0 ? "draft" : null, marked: false, "1:0", Start);

        Assert.Equal(ELivePlan.Stuck, result);
    }

    [Fact]
    public void Stuck_StartsOver()
    {
        LiveRun run = new();
        for (int i = 0; i <= LiveRun.MaxRepeats; i++)
            run.Record("npc", marked: true, "1:0", Start);

        Assert.Equal(ELivePlan.Planned, run.Record("npc", marked: true, "1:0", Start));
        Assert.Equal(0, run.Repeats);
    }

    [Fact]
    public void MovingTarget_SameKey()
    {
        QuestStep here = new(EInteractionType.Interact, 100, new Vector3(1, 0, 0), 132);
        QuestStep there = new(EInteractionType.Interact, 100, new Vector3(9, 0, 0), 132);
        QuestStep other = new(EInteractionType.Interact, 200, new Vector3(1, 0, 0), 132);

        QuestStep withItem = new(EInteractionType.UseItem, 100, new Vector3(1, 0, 0), 132) { ItemId = 2000555 };

        Assert.Equal(LiveRun.Key(1, here), LiveRun.Key(1, there));
        // Talking and then trying the key item is still the same target making no progress.
        Assert.Equal(LiveRun.Key(1, here), LiveRun.Key(1, withItem));
        Assert.NotEqual(LiveRun.Key(1, here), LiveRun.Key(1, other));
        Assert.NotEqual(LiveRun.Key(1, here), LiveRun.Key(2, here));
    }

    [Fact]
    public void AreaSteps_KeyedByPlace()
    {
        QuestStep here = new(EInteractionType.WalkTo, null, new Vector3(1, 0, 0), 132);
        QuestStep there = new(EInteractionType.WalkTo, null, new Vector3(9, 0, 0), 132);
        QuestStep fight = new(EInteractionType.Combat, null, new Vector3(1, 0, 0), 132) { KillEnemyDataIds = [300] };
        QuestStep fightMoved = new(EInteractionType.Combat, null, new Vector3(9, 0, 0), 132) { KillEnemyDataIds = [300] };

        Assert.NotEqual(LiveRun.Key(1, here), LiveRun.Key(1, there));
        Assert.Equal(LiveRun.Key(1, fight), LiveRun.Key(1, fightMoved));
    }

    [Fact]
    public void FinishedStep_SettlesFirst()
    {
        Assert.True(LiveRun.IsSettling(Start, Start));
        Assert.True(LiveRun.IsSettling(Start, Start + LiveRun.Settle - TimeSpan.FromMilliseconds(1)));
        Assert.False(LiveRun.IsSettling(Start, Start + LiveRun.Settle));
    }

    [Fact]
    public void Replan_WaitsAfterPlan()
    {
        LiveRun run = new();
        Assert.True(run.CanReplan(Start));

        run.Record("npc", marked: true, "1:0", Start);

        Assert.False(run.CanReplan(Start + LiveRun.ReplanDelay - TimeSpan.FromMilliseconds(1)));
        Assert.True(run.CanReplan(Start + LiveRun.ReplanDelay));
    }
}
