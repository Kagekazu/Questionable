// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Questionable.Controller;
using Questionable.Data;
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

    private static Vector3 Above(Vector3 position) => position with { Y = position.Y + LivePlanner.AreaPadding };

    private static LiveState State(IReadOnlyList<QuestObject>? objects = null,
        IReadOnlyList<QuestMarker>? markers = null, byte sequence = 1) =>
        new(sequence, objects, markers ?? [], Zone, Player);

    private static QuestSequence FightDraft() => new()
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

        Assert.Equal((EInteractionType.WalkTo, OtherZone, Above(Far)), (step.InteractionType, step.TerritoryId, step.Position!.Value));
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

        Assert.Equal((EInteractionType.Combat, Above(Far)), (step.InteractionType, step.Position!.Value));
        Assert.Equal([300u], step.KillEnemyDataIds);
        Assert.Equal(Vector3.One, draft.Steps[0].Position);
    }

    [Fact]
    public void Fight_MovesToSpawn()
    {
        Vector3 spawn = new(60, 0, 5);
        LiveState state = State(markers: [new(1, 0, Zone, Far, 30)]) with
        {
            Draft = FightDraft(),
            Spawn = (enemies, zone, near) => enemies.SequenceEqual([300u]) && zone == Zone ? spawn : null,
        };

        Assert.Equal(spawn, LivePlanner.Plan(state)!.Position);
    }

    [Fact]
    public void SheetTarget_BeatsOtherMarked()
    {
        LiveState state = State([Npc(100, Near), Npc(200, Far)]) with { Objectives = [new(1, 0, 200)] };

        Assert.Equal(200u, LivePlanner.Plan(state)!.DataId);
    }

    [Fact]
    public void UnlistedObject_LeftAlone()
    {
        QuestObject door = new(2000100, ObjectKind.EventObj, Near, Targetable: true, Marked: false);
        QuestObject crate = new(2000200, ObjectKind.EventObj, Far, Targetable: true, Marked: false);
        LiveState state = State([door, crate]) with { Objectives = [new(1, 0, 2000200)] };

        Assert.Equal(2000200u, LivePlanner.Plan(state)!.DataId);
    }

    [Fact]
    public void NoMarker_UsesSheetPlace()
    {
        LiveState state = State() with
        {
            Objectives = [new(1, 0, 100)],
            Locate = id => id == 100 ? new QuestMarker(7, 100, OtherZone, Far, 0) : null,
        };

        QuestStep step = LivePlanner.Plan(state)!;

        Assert.Equal((EInteractionType.Interact, 100u, OtherZone, Far),
            (step.InteractionType, step.DataId!.Value, step.TerritoryId, step.Position!.Value));
    }

    [Fact]
    public void MissingItem_CraftedFirst()
    {
        LiveState state = State([Npc(100, Near)]) with { Needs = [(new ItemNeed(5361, 3), EItemSource.Craft)] };

        QuestStep step = LivePlanner.Plan(state)!;

        Assert.Equal((EInteractionType.Craft, 5361u, 3), (step.InteractionType, step.ItemId!.Value, step.ItemCount!.Value));
    }

    [Fact]
    public void MissingItem_Gathered()
    {
        LiveState state = State([Npc(100, Near)]) with { Needs = [(new ItemNeed(5111, 10), EItemSource.Gather)] };

        QuestStep step = LivePlanner.Plan(state)!;

        Assert.Equal(EInteractionType.Gather, step.InteractionType);
        Assert.Equal((5111u, 10), (step.ItemsToGather[0].ItemId, step.ItemsToGather[0].ItemCount));
    }

    [Fact]
    public void UnknownItem_DoesNotBlock()
    {
        LiveState state = State([Npc(100, Near)]) with { Needs = [(new ItemNeed(1, 1), EItemSource.Unknown)] };

        Assert.Equal(EInteractionType.Interact, LivePlanner.Plan(state)!.InteractionType);
    }

    [Theory]
    [InlineData(false, 2000555u, EInteractionType.Interact)]
    [InlineData(true, 2000555u, EInteractionType.UseItem)]
    [InlineData(true, 0u, EInteractionType.Interact)]
    public void KeyItem_TriedAfterTalk(bool tryItem, uint item, EInteractionType expected)
    {
        LiveState state = State([Npc(100, Near)]) with { EventItem = item, TryItem = tryItem };

        QuestStep step = LivePlanner.Plan(state)!;

        Assert.Equal(expected, step.InteractionType);
        Assert.Equal(expected == EInteractionType.UseItem ? item : null, step.ItemId);
    }

    [Fact]
    public void KeyItem_NeverOnTurnIn()
    {
        LiveState state = State([Npc(100, Near)], sequence: 255) with { EventItem = 2000555, TryItem = true };

        Assert.Equal(EInteractionType.CompleteQuest, LivePlanner.Plan(state)!.InteractionType);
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
