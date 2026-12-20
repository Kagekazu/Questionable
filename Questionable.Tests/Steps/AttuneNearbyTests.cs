using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Questionable.Controller.Steps.Common;
using Questionable.Model.Common;
using Questionable.Model.Questing;
using Xunit;
using static Questionable.Controller.Steps.Common.AttuneNearby;

namespace Questionable.Tests.Steps;

public sealed class AttuneNearbyTests
{
    private const uint Current = 2005000;

    private const uint Porter = 1001607;

    private static List<Spot> Pick(bool withCurrents = true, Func<uint, bool>? skipped = null, bool withPorters = true, params Seen[] seen) =>
        AttuneNearby.Pick(seen, Vector3.Zero, new Lookup(_ => false, x => x == Current ? 7u : null, _ => false,
            x => x == Porter ? 1179662u : null, _ => false, withCurrents, withPorters), skipped ?? (_ => false));

    [Fact]
    public void NearbyUnattuned_PickedNearestFirst()
    {
        List<Spot> spots = Pick(seen:
        [
            new(ObjectKind.Aetheryte, (uint)EAetheryteLocation.Gridania, new(40, 0, 0), true),
            new(ObjectKind.Aetheryte, (uint)EAetheryteLocation.GridaniaArcher, new(10, 0, 0), true),
            new(ObjectKind.EventObj, Current, new(20, 0, 0), true),
        ]);

        Assert.Equal([(EKind.AethernetShard, 10f), (EKind.AetherCurrent, 20f), (EKind.Aetheryte, 40f)],
            spots.Select(x => (x.Kind, x.Position.X)));
    }

    [Theory]
    [InlineData(60f, true, true, false)]
    [InlineData(10f, false, true, false)]
    [InlineData(10f, true, false, false)]
    [InlineData(10f, true, true, true)]
    public void Current_OnlyCloseTargetableAndWanted(float distance, bool targetable, bool withCurrents, bool expected) =>
        Assert.Equal(expected, Pick(withCurrents, seen: new Seen(ObjectKind.EventObj, Current, new(distance, 0, 0), targetable)).Count == 1);

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Porter_OnlyFromLevelTen(bool withPorters, int expected) =>
        Assert.Equal(expected, Pick(withPorters: withPorters, seen: new Seen(ObjectKind.EventNpc, Porter, new(5, 0, 0), true)).Count);

    [Theory]
    [InlineData(true, 2u)]
    [InlineData(false, 3u)]
    public void OnArrival_NearestMissingToTarget(bool secondMissing, uint expected) =>
        Assert.Equal(expected, AttuneNearby.Nearest([(1, new(90, 0, 0)), (2, new(10, 0, 0)), (3, new(30, 0, 0))], Vector3.Zero,
            x => x != 1 && (secondMissing || x != 2)));

    [Fact]
    public void FailedSpot_Skipped() =>
        Assert.Empty(Pick(skipped: x => x == Current, seen: new Seen(ObjectKind.EventObj, Current, new(5, 0, 0), true)));

    [Theory]
    [InlineData(EInteractionType.Interact, true)]
    [InlineData(EInteractionType.WaitForNpcAtPosition, false)]
    [InlineData(EInteractionType.Duty, false)]
    [InlineData(EInteractionType.AttuneAetheryte, false)]
    public void Steps_ThatMayDetour(EInteractionType type, bool expected) =>
        Assert.Equal(expected, AttuneNearby.Allowed(new QuestSequence(), new QuestStep { InteractionType = type }));
}
