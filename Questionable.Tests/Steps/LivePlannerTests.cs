// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Questionable.Controller;
using Questionable.Functions;
using Questionable.Model.Questing;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class LivePlannerTests
{
    private const uint Zone = 132;
    private const uint OtherZone = 148;
    private static readonly Vector3 Player = Vector3.Zero;
    private static readonly Vector3 Near = new(5, 0, 0);
    private static readonly Vector3 Far = new(50, 0, 0);

    private static QuestObject Npc(uint id, Vector3 position, bool marked = true, bool anyIcon = false) =>
        new(id, ObjectKind.EventNpc, position, Targetable: true, marked, anyIcon || marked);

    private static QuestStep? Plan(IReadOnlyList<QuestObject>? objects = null,
        IReadOnlyList<QuestMarker>? markers = null, byte sequence = 1, QuestSequence? draft = null) =>
        LivePlanner.Plan(sequence, objects, markers ?? [], Zone, Player, draft);

    [Fact]
    public void MarkedNpc_TalkedTo()
    {
        QuestStep step = Plan([Npc(100, Near)])!;

        Assert.Equal((EInteractionType.Interact, 100u, Near, Zone),
            (step.InteractionType, step.DataId!.Value, step.Position!.Value, step.TerritoryId));
    }

    [Fact]
    public void NearestMarked_Wins() =>
        Assert.Equal(200u, Plan([Npc(100, Far), Npc(200, Near)])!.DataId);

    [Fact]
    public void DoneNpc_LeftAlone()
    {
        QuestMarker marker = new(1, 200, Zone, Far, 0);

        Assert.Equal(200u, Plan([Npc(100, Near, marked: false)], [marker])!.DataId);
    }

    [Fact]
    public void EventObj_NeedsNoIcon()
    {
        QuestObject crate = new(2000100, ObjectKind.EventObj, Near, Targetable: true, Marked: false);
        QuestObject used = new(2000200, ObjectKind.EventObj, Vector3.Zero, Targetable: false, Marked: false);

        Assert.Equal(2000100u, Plan([used, crate])!.DataId);
    }

    [Fact]
    public void MarkedNpc_BeatsNearerObject()
    {
        QuestObject crate = new(2000100, ObjectKind.EventObj, Near, Targetable: true, Marked: false);

        Assert.Equal(100u, Plan([crate, Npc(100, Far)])!.DataId);
    }

    [Fact]
    public void MarkedEnemy_Fought()
    {
        QuestObject enemy = new(300, ObjectKind.BattleNpc, Near, Targetable: true, Marked: true);

        QuestStep step = Plan([enemy])!;

        Assert.Equal((EInteractionType.Combat, EEnemySpawnType.OverworldEnemies),
            (step.InteractionType, step.EnemySpawnType!.Value));
        Assert.Equal([300u], step.KillEnemyDataIds);
    }

    [Fact]
    public void LastSequence_TurnsIn() =>
        Assert.Equal(EInteractionType.CompleteQuest, Plan([Npc(100, Near)], sequence: 255)!.InteractionType);

    [Fact]
    public void Marker_ThisZoneFirst()
    {
        QuestMarker elsewhere = new(1, 100, OtherZone, Near, 0);
        QuestMarker here = new(2, 200, Zone, Far, 0);

        QuestStep step = Plan(markers: [elsewhere, here])!;

        Assert.Equal((200u, Zone, Far), (step.DataId!.Value, step.TerritoryId, step.Position!.Value));
    }

    [Fact]
    public void AreaMarker_WalkedTo()
    {
        QuestStep step = Plan(markers: [new(1, 0, OtherZone, Far, 30)])!;

        Assert.Equal((EInteractionType.WalkTo, OtherZone, Far), (step.InteractionType, step.TerritoryId, step.Position!.Value));
        Assert.Null(step.DataId);
    }

    [Fact]
    public void AreaMarker_UsesDraftFight()
    {
        QuestSequence draft = new()
        {
            Sequence = 1,
            Steps =
            [
                new QuestStep(EInteractionType.Combat, null, Vector3.One, Zone)
                {
                    EnemySpawnType = EEnemySpawnType.OverworldEnemies,
                    KillEnemyDataIds = [300],
                },
            ],
        };

        QuestStep step = Plan(markers: [new(1, 0, Zone, Far, 30)], draft: draft)!;

        Assert.Equal((EInteractionType.Combat, Far), (step.InteractionType, step.Position!.Value));
        Assert.Equal([300u], step.KillEnemyDataIds);
        Assert.Equal(Vector3.One, draft.Steps[0].Position);
    }

    [Fact]
    public void DraftItem_UsedOnTarget()
    {
        QuestSequence draft = new()
        {
            Sequence = 1,
            Steps = [new QuestStep(EInteractionType.UseItem, 100, Vector3.One, Zone) { ItemId = 2000555 }],
        };

        QuestStep step = Plan([Npc(100, Near)], draft: draft)!;

        Assert.Equal((EInteractionType.UseItem, 2000555u, Near), (step.InteractionType, step.ItemId!.Value, step.Position!.Value));
    }

    [Fact]
    public void DraftHint_NeverReplacesTurnIn()
    {
        QuestSequence draft = new()
        {
            Sequence = 255,
            Steps = [new QuestStep(EInteractionType.UseItem, 100, Vector3.One, Zone) { ItemId = 2000555 }],
        };

        Assert.Equal(EInteractionType.CompleteQuest, Plan([Npc(100, Near)], sequence: 255, draft: draft)!.InteractionType);
    }

    [Fact]
    public void NothingMarked_NoStep()
    {
        Assert.Null(Plan());
        Assert.Null(Plan([Npc(100, Near, marked: false)]));
    }

    [Theory]
    [InlineData(ObjectKind.EventNpc, true, false, false, true)]
    [InlineData(ObjectKind.EventNpc, true, true, true, false)]
    // Another quest's icon: not ours to judge.
    [InlineData(ObjectKind.EventNpc, true, false, true, false)]
    [InlineData(ObjectKind.EventNpc, false, false, false, false)]
    [InlineData(ObjectKind.EventObj, false, false, false, true)]
    [InlineData(ObjectKind.EventObj, true, false, false, false)]
    public void LooksDone_NeedsNoIconLeft(ObjectKind kind, bool targetable, bool marked, bool anyIcon, bool done) =>
        Assert.Equal(done, LivePlanner.LooksDone(new QuestObject(100, kind, Near, targetable, marked, anyIcon)));
}
