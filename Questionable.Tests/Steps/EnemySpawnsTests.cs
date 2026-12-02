// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using System.Numerics;
using Questionable.Data;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class EnemySpawnsTests
{
    // The game's own direction: world position to the coordinate shown on the map.
    private static float ToMap(float world, ushort sizeFactor, short offset)
    {
        float scale = sizeFactor / 100f;
        return 41f / scale * ((world + offset) * scale + 1024f) / 2048f + 1f;
    }

    [Theory]
    [InlineData(-338.7f, 100, 0)]
    [InlineData(421.5f, 100, -175)]
    [InlineData(-12.25f, 200, 40)]
    [InlineData(700f, 95, 0)]
    public void ToWorld_UndoesMapCoordinate(float world, ushort sizeFactor, short offset) =>
        Assert.Equal(world, EnemySpawns.ToWorld(ToMap(world, sizeFactor, offset), sizeFactor, offset), 0.01f);

    [Fact]
    public void MapCentre_IsWorldOrigin() =>
        Assert.Equal(0f, EnemySpawns.ToWorld(21.5f, 100, 0), 0.01f);

    [Fact]
    public void Pick_NearestKeepsQuestHeight()
    {
        Vector3 near = new(10, 42, 10);

        Vector3? spot = EnemySpawns.Pick([new(100, 100), new(20, 15), new(-60, 10)], near);

        Assert.Equal(new Vector3(20, 42, 15), spot);
    }

    [Fact]
    public void Pick_IgnoresOtherGroups()
    {
        Vector3 near = new(0, 0, 0);

        Assert.Null(EnemySpawns.Pick([new(EnemySpawns.MaxDistance + 1, 0)], near));
        Assert.Null(EnemySpawns.Pick([], near));
    }
}
