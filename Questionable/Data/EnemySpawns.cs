// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Lumina.Excel.Sheets;
using LuminaSupplemental.Excel.Model;
using LuminaSupplemental.Excel.Services;

namespace Questionable.Data;

// Where overworld enemies stand, from LuminaSupplemental's crowd-sourced spawn list.
[RegisterSingleton]
internal sealed class EnemySpawns(IDataManager dataManager, ILogger<EnemySpawns> logger)
{
    // A spawn point further than this from where the quest points is another group of the same enemy.
    internal const float MaxDistance = 150f;

    private readonly Lock _lock = new();
    private ILookup<(uint Enemy, uint Territory), Vector2>? _spawns;

    // The list only has map coordinates, so the height comes from the place the quest points at.
    internal Vector3? Nearest(IReadOnlyList<uint> enemies, uint territoryId, Vector3 near)
    {
        if (enemies.Count == 0 ||
            dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId)?.Map.ValueNullable is not { } map)
            return null;

        ILookup<(uint, uint), Vector2> spawns = Load();
        return Pick(enemies.SelectMany(x => spawns[(x, territoryId)])
            .Select(x => new Vector2(ToWorld(x.X, map.SizeFactor, map.OffsetX), ToWorld(x.Y, map.SizeFactor, map.OffsetY))),
            near);
    }

    internal static Vector3? Pick(IEnumerable<Vector2> spawns, Vector3 near)
    {
        Vector2 flat = new(near.X, near.Z);
        Vector2? best = spawns
            .Where(x => Vector2.Distance(x, flat) <= MaxDistance)
            .OrderBy(x => Vector2.Distance(x, flat))
            .Cast<Vector2?>()
            .FirstOrDefault();
        return best is { } spot ? new Vector3(spot.X, near.Y, spot.Y) : null;
    }

    // The inverse of the game's map coordinate formula.
    internal static float ToWorld(float map, ushort sizeFactor, short offset)
    {
        float scale = sizeFactor / 100f;
        return ((map - 1f) * scale / 41f * 2048f - 1024f) / scale - offset;
    }

    private ILookup<(uint, uint), Vector2> Load()
    {
        using Lock.Scope scope = _lock.EnterScope();
        if (_spawns != null)
            return _spawns;

        try
        {
            List<MobSpawnPosition> rows = CsvLoader.LoadResource<MobSpawnPosition>(CsvLoader.MobSpawnResourceName,
                true, out List<string> failed, out List<Exception> _, dataManager.GameData,
                dataManager.GameData.Options.DefaultExcelLanguage);
            logger.LogInformation("Loaded {Count} enemy spawn points ({Failed} unreadable)", rows.Count, failed.Count);
            _spawns = rows.ToLookup(x => (x.BNpcBaseId, x.TerritoryTypeId), x => new Vector2(x.Position.X, x.Position.Y));
        }
#pragma warning disable CA1031
        catch (Exception e)
        {
            logger.LogWarning(e, "Enemy spawn points are unavailable");
            _spawns = Enumerable.Empty<Vector2>().ToLookup(_ => (0u, 0u));
        }
#pragma warning restore CA1031

        return _spawns;
    }
}
