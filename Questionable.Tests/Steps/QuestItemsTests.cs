// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Questionable.Data;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class QuestItemsTests
{
    [Fact]
    public void Missing_SkipsWhatIsHeld()
    {
        Dictionary<uint, int> bag = new() { [100] = 3, [200] = 1 };

        IReadOnlyList<ItemNeed> missing = QuestItems.Missing(
            [new(100, 3), new(200, 5), new(300, 1)], x => bag.GetValueOrDefault(x));

        Assert.Equal([new ItemNeed(200, 5), new ItemNeed(300, 1)], missing);
    }

    [Theory]
    [InlineData("Deliver three bronze ingots to Brithael.", "Bronze Ingot", true)]
    [InlineData("Deliver the maple lumber to Beatin.", "Maple Lumber", true)]
    [InlineData("Speak with Brithael.", "Bronze Ingot", false)]
    [InlineData("Deliver the ore.", "", false)]
    public void Mentions_FindsItemInTodo(string todo, string item, bool expected) =>
        Assert.Equal(expected, QuestItems.Mentions(todo, item));

    [Fact]
    public void Missing_MergesSameItem()
    {
        // The sheet and an open hand-over window can both name the item.
        IReadOnlyList<ItemNeed> missing = QuestItems.Missing(
            [new(100, 3), new(100, 6, HighQuality: true)], _ => 4);

        Assert.Equal([new ItemNeed(100, 6, HighQuality: true)], missing);
    }
}
