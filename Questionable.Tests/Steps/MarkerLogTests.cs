using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Questionable.Controller;
using Questionable.Functions;
using Questionable.Model.Questing;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class MarkerLogTests
{
    private static readonly QuestStep Talk = new(EInteractionType.Interact, 100, new(1, 2, 3), 140);

    [Fact]
    public void OnlyOwnTrip_Logged()
    {
        Assert.True(MarkerLog.IsTripFor(Talk, 100, null));
        Assert.False(MarkerLog.IsTripFor(Talk, 8, new(1, 2, 3)));
        Assert.True(MarkerLog.IsTripFor(new(EInteractionType.WalkTo, null, new(1, 2, 3), 140), null, new(1, 2, 3)));
        Assert.False(MarkerLog.IsTripFor(new(EInteractionType.Craft, null, null, 140), null, null));
    }

    [Fact]
    public void Row_MarkedObjectsFirst()
    {
        string[] row = MarkerLog.Row(new(2026, 12, 21), 5, 2, 0, Talk, fromGame: true, redo: false, 140, Vector3.Zero,
            [new(101, ObjectKind.EventNpc, new(1, 0, 0), true, false), new(100, ObjectKind.EventNpc, new(4, 0, 0), true, true)],
            [new(100, 140, new(4, 0, 0), 1.5f)], [(100, ObjectKind.EventNpc, 71201, new(4, 0, 0))]).TrimEnd('\n').Split('\t');

        Assert.Equal(["2026-12-21T00:00:00", "5", "2", "0", "Interact", "game", "0", "140", "100", "1.0 2.0 3.0",
            "100/EventNpc/icon/target/4.0 101/EventNpc/-/target/1.0", "100/140/r2/4.0", "100/EventNpc/71201/4.0"], row);
    }
}
