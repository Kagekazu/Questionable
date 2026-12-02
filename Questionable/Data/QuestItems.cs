// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using ECommons.ExcelServices;
using Lumina.Excel.Sheets;
using Questionable.AutoGen;
using LuminaSupplemental.Excel.Model;
using LuminaSupplemental.Excel.Services;
using Quest = Lumina.Excel.Sheets.Quest;

namespace Questionable.Data;

// The items a quest wants handed in, and whether they can be crafted or gathered.
[RegisterSingleton]
internal sealed class QuestItems(IDataManager dataManager, QuestGameData gameData, ILogger<QuestItems> logger)
{
    private readonly Lock _lock = new();
    private ILookup<uint, ItemNeed>? _required;
    private HashSet<uint>? _gathered;

    // Only what this sequence hands over: the lists are per quest, and an item made again after it was handed
    // over is wasted. The hand-over window is the exact answer; this only saves the walk to find out.
    internal IReadOnlyList<ItemNeed> For(ushort questId, Job job, byte sequence, IReadOnlyCollection<uint> targets)
    {
        uint rowId = 0x10000u + questId;
        if (dataManager.GetExcelSheet<Quest>().GetRowOrDefault(rowId) is not { } quest)
            return [];

        List<ItemNeed> needs = [];
        if (Required()[rowId].ToList() is { Count: > 0 } required)
        {
            IReadOnlyList<string> texts = gameData.TodoTexts(quest);
            List<string> todos =
            [
                .. Enumerable.Range(0, Math.Min(texts.Count, quest.TodoParams.Count))
                    .Where(x => quest.TodoParams[x].ToDoCompleteSeq == sequence)
                    .Select(x => texts[x]),
            ];
            needs.AddRange(required.Where(x => todos.Any(y => Mentions(y, Name(x.ItemId)))));
        }

        // Class deliveries ask each class for its own item, and name the NPC who takes it.
        if (quest.QuestClassJobSupply.RowId > 0 && quest.QuestClassJobSupply.ValueNullable is { } supplies)
        {
            foreach (QuestClassJobSupply supply in supplies)
            {
                if (supply.Item.RowId != 0 && supply.AmountRequired > 0 &&
                    targets.Contains(supply.ENpcResident.RowId) &&
                    QuestInfoUtils.AsList(supply.ClassJobCategory.ValueNullable).Contains(job) &&
                    needs.All(x => x.ItemId != supply.Item.RowId))
                    needs.Add(new ItemNeed(supply.Item.RowId, supply.AmountRequired, supply.ItemHQ));
            }
        }

        return needs;
    }

    // "Deliver three bronze ingots to Brithael." names the bronze ingot.
    internal static bool Mentions(string todo, string itemName) =>
        itemName.Length > 2 && todo.Contains(itemName, StringComparison.OrdinalIgnoreCase);

    internal EItemSource Source(uint itemId)
    {
        if (dataManager.GetExcelSheet<RecipeLookup>().GetRowOrDefault(itemId) != null)
            return EItemSource.Craft;

        using Lock.Scope scope = _lock.EnterScope();
        _gathered ??= [.. dataManager.GetExcelSheet<GatheringItem>().Where(x => x.Item.RowId != 0).Select(x => x.Item.RowId)];
        return _gathered.Contains(itemId) ? EItemSource.Gather : EItemSource.Unknown;
    }

    internal string Name(uint itemId) =>
        dataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() is { Length: > 0 } name
            ? name
            : itemId.ToString(CultureInfo.InvariantCulture);

    // What is still missing, given how many of each item the player holds.
    internal static IReadOnlyList<ItemNeed> Missing(IEnumerable<ItemNeed> needs, Func<uint, int> owned) =>
    [
        .. needs
            .GroupBy(x => x.ItemId)
            .Select(x => new ItemNeed(x.Key, x.Max(y => y.Count), x.Any(y => y.HighQuality)))
            .Where(x => owned(x.ItemId) < x.Count),
    ];

    private ILookup<uint, ItemNeed> Required()
    {
        using Lock.Scope scope = _lock.EnterScope();
        if (_required != null)
            return _required;

        try
        {
            List<QuestRequiredItem> rows = CsvLoader.LoadResource<QuestRequiredItem>(
                CsvLoader.QuestRequiredItemResourceName, true, out List<string> _, out List<Exception> _,
                dataManager.GameData, dataManager.GameData.Options.DefaultExcelLanguage);
            _required = rows.ToLookup(x => x.QuestId, x => new ItemNeed(x.ItemId, (int)x.Quantity, x.IsHq));
        }
#pragma warning disable CA1031
        catch (Exception e)
        {
            logger.LogWarning(e, "Quest item requirements are unavailable");
            _required = Enumerable.Empty<ItemNeed>().ToLookup(_ => 0u);
        }
#pragma warning restore CA1031

        return _required;
    }
}

internal enum EItemSource
{
    Unknown,
    Craft,
    Gather,
}

internal readonly record struct ItemNeed(uint ItemId, int Count, bool HighQuality = false);
