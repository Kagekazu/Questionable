using Questionable.Controller.Steps.Movement;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using QuestProgress = Questionable.Controller.QuestController.QuestProgress;

namespace Questionable.Controller;

[RegisterSingleton]
internal sealed class MarkerLog(
    Configuration configuration,
    QuestMarks marks,
    RedoUtil redoUtil,
    IClientState clientState,
    IObjectTable objectTable,
    IDalamudPluginInterface pluginInterface,
    ILogger<MarkerLog> logger)
{
    private const string Header =
        "time\tquest\tsequence\tstep\ttype\tsource\tng+\tzone\ttarget\tposition\tquest objects\tmap markers\ticons nearby\n";

    internal void Arrived(QuestProgress progress, Travel.Task travel)
    {
        if (!configuration.Advanced.LogQuestMarkers || progress.Sequence == 0 || progress.Quest.Id is not QuestId questId ||
            progress.FindSequence() is not { } sequence || progress.FindStep() is not { } step ||
            !IsTripFor(step, travel.DataId, travel.Position) || objectTable[0]?.Position is not { } player)
            return;

        try
        {
            string file = Path.Combine(pluginInterface.ConfigDirectory.FullName, "marker-log.tsv");
            if (!File.Exists(file))
                File.WriteAllText(file, Header);
            File.AppendAllText(file, Row(DateTime.Now, questId.Value, progress.Sequence, progress.Step, step, sequence.FromGameData,
                redoUtil.IsActive(), clientState.TerritoryType, player, marks.Objects(questId.Value), marks.Markers(questId.Value), Icons()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Could not write the marker log");
        }
    }

    // Trips to an aetheryte or porter on the way aren't the step's own.
    internal static bool IsTripFor(QuestStep step, uint? dataId, Vector3? position) =>
        dataId != null ? dataId == step.DataId : position != null && position == step.Position;

    internal static string Row(DateTime time, ushort quest, byte sequence, int index, QuestStep step, bool fromGame, bool redo, uint zone,
        Vector3 player, IEnumerable<QuestObject> objects, IEnumerable<QuestMarker> markers, IEnumerable<(uint Id, ObjectKind Kind, uint Icon, Vector3 Position)> icons)
    {
        string Far(Vector3 position) => string.Create(CultureInfo.InvariantCulture, $"{Vector3.Distance(position, player):0.0}");

        return string.Join('\t',
            time.ToString("s", CultureInfo.InvariantCulture),
            string.Create(CultureInfo.InvariantCulture, $"{quest}\t{sequence}\t{index}"),
            step.InteractionType,
            fromGame ? "game" : "path",
            redo ? 1 : 0,
            zone.ToString(CultureInfo.InvariantCulture),
            step.DataId?.ToString(CultureInfo.InvariantCulture) ?? string.Join('+', step.KillEnemyDataIds.Concat(step.ComplexCombatData.Select(x => x.DataId)).Distinct()),
            step.Position is { } p ? string.Create(CultureInfo.InvariantCulture, $"{p.X:0.0} {p.Y:0.0} {p.Z:0.0}") : "",
            string.Join(' ', objects.OrderByDescending(x => x.Marked).ThenBy(x => Vector3.Distance(x.Position, player))
                .Select(x => $"{x.BaseId}/{x.Kind}/{(x.Marked ? "icon" : "-")}/{(x.Targetable ? "target" : "-")}/{Far(x.Position)}")),
            string.Join(' ', markers.Select(x => $"{x.ObjectId}/{x.TerritoryId}/r{x.Radius.ToString("0", CultureInfo.InvariantCulture)}/{Far(x.Position)}")),
            string.Join(' ', icons.OrderBy(x => Vector3.Distance(x.Position, player)).Select(x => $"{x.Id}/{x.Kind}/{x.Icon}/{Far(x.Position)}"))) + "\n";
    }

    private unsafe List<(uint Id, ObjectKind Kind, uint Icon, Vector3 Position)> Icons() =>
    [
        .. objectTable.Where(x => x.ObjectKind is ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.BattleNpc)
            .Select(x => (x.BaseId, x.ObjectKind, ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)x.Address)->NamePlateIconId, x.Position))
            .Where(x => x.Item3 != 0),
    ];
}
