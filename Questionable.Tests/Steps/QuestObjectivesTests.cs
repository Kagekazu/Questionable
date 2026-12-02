// Authored with LLM assistance, changes must be reviewed and owned by a human.
// Initial version reviewed and owned by @Kagekazu

using Questionable.Data;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class QuestObjectivesTests
{
    [Fact]
    public void Read_KeepsTodoTargetsOnly()
    {
        // Quest 4270: one NPC in sequence 1; two objects and the NPC again in sequence 2.
        IReadOnlyList<Objective> objectives = QuestObjectives.Read(
        [
            (1041152u, (byte)1, (byte)0),
            (1041153u, (byte)1, (byte)255),
            (2012395u, (byte)2, (byte)1),
            (2012396u, (byte)2, (byte)1),
            (1041152u, (byte)2, (byte)1),
            (1037469u, (byte)255, (byte)2),
        ]);

        Assert.Equal([new(1, 0, 1041152), new(2, 1, 2012395), new(2, 1, 2012396), new(2, 1, 1041152), new(255, 2, 1037469)],
            objectives);
    }

    [Fact]
    public void Read_DropsTriggersAndRepeats()
    {
        IReadOnlyList<Objective> objectives = QuestObjectives.Read(
        [
            (0u, (byte)1, (byte)0),
            (5000000u, (byte)1, (byte)0),
            (5020000u, (byte)1, (byte)0),
            (14100u, (byte)1, (byte)0),
            (1000100u, (byte)1, (byte)0),
            (1000100u, (byte)1, (byte)0),
        ]);

        Assert.Equal([new Objective(1, 0, 1000100)], objectives);
    }

    [Fact]
    public void SharedTodo_IsNotOnlyTarget()
    {
        Objective alone = new(1, 0, 100);
        Objective first = new(2, 1, 200);
        Objective second = new(2, 1, 300);
        IReadOnlyList<Objective> all = [alone, first, second];

        Assert.True(QuestObjectives.IsOnlyTarget(all, alone));
        Assert.False(QuestObjectives.IsOnlyTarget(all, first));
    }
}
