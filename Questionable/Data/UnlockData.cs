using Lumina.Excel.Sheets;
using Questionable.AutoGen;

namespace Questionable.Data;

[RegisterSingleton]
internal sealed class UnlockData(IDataManager dataManager, AetheryteData aetheryteData, QuestGameData gameData)
{
    private readonly Dictionary<uint, (uint Id, Vector3 Position)[]> _porters = [];

    private readonly Lazy<Dictionary<uint, uint>> _currents = new(() =>
    {
        HashSet<uint> currents = [.. dataManager.GetExcelSheet<AetherCurrent>().Select(x => x.RowId)];
        return dataManager.GetExcelSheet<EObj>().Where(x => currents.Contains(x.Data.RowId))
            .DistinctBy(x => x.RowId).ToDictionary(x => x.RowId, x => x.Data.RowId);
    });

    // Porters are NPCs with the stand in their event list, or objects pointing at it.
    private readonly Lazy<Dictionary<uint, uint>> _taxiStands = new(() =>
    {
        HashSet<uint> stands = [.. dataManager.GetExcelSheet<ChocoboTaxiStand>().Select(x => x.RowId)];
        return dataManager.GetExcelSheet<ENpcBase>()
            .SelectMany(x => x.ENpcData.Where(y => stands.Contains(y.RowId)).Select(y => (Id: x.RowId, Stand: y.RowId)))
            .Concat(dataManager.GetExcelSheet<EObj>().Where(x => stands.Contains(x.Data.RowId)).Select(x => (Id: x.RowId, Stand: x.Data.RowId)))
            .DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Stand);
    });

    public IEnumerable<(uint Id, Vector3 Position)> AetherytesIn(uint territoryId) =>
        dataManager.GetExcelSheet<Aetheryte>()
            .Where(x => x is { IsAetheryte: true } && x.Territory.RowId == territoryId &&
                        aetheryteData.Locations.ContainsKey((EAetheryteLocation)x.RowId))
            .Select(x => (x.RowId, aetheryteData.Locations[(EAetheryteLocation)x.RowId]));

    public IReadOnlyList<(uint Id, Vector3 Position)> PortersIn(uint territoryId)
    {
        if (!_porters.TryGetValue(territoryId, out (uint Id, Vector3 Position)[]? porters))
            _porters[territoryId] = porters = [.. _taxiStands.Value.Keys.SelectMany(x => gameData.LayerPositions(x, territoryId).Select(p => (x, p)))];
        return porters;
    }

    public uint? CurrentOf(uint dataId) => _currents.Value.TryGetValue(dataId, out uint id) ? id : null;

    public uint? TaxiStandOf(uint dataId) => _taxiStands.Value.TryGetValue(dataId, out uint id) ? id : null;
}
