using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Questionable.AutoGen;
using Questionable.Data;
using Questionable.Domain;
using Questionable.Model.Questing;
using Questionable.Tests.AutoGen;
using Questionable.Tests.TestData;
using Xunit;

namespace Questionable.Tests.Steps;

public sealed class ImplicitStepsTests
{
    private static readonly StageTarget Near = new(EInteractionType.Interact, 300, 140, new(10, 0, 0));
    private static readonly StageTarget Far = new(EInteractionType.Interact, 400, 140, new(50, 0, 0));

    [Fact]
    public void EmptyStage_TakesTarget()
    {
        QuestRoot root = Root("""{"Sequence":2,"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [Near]));

        QuestStep step = Assert.Single(root.QuestSequence[0].Steps);
        Assert.Equal((EInteractionType.Interact, 300u, Near.Position, 140u),
            (step.InteractionType, step.DataId!.Value, step.Position!.Value, step.TerritoryId));
        Assert.Empty(step.CompletionQuestVariablesFlags);
        Assert.True(root.QuestSequence[0].FromGameData);
    }

    [Fact]
    public void SetupSteps_ComeFirstWithoutFlags()
    {
        QuestRoot root = Root("""{"Sequence":1,"Steps":[]}""");
        StageTarget setup = new(EInteractionType.CreateGearset, 0, 140, default) { Setup = new QuestStep(EInteractionType.CreateGearset, null, null, 140) };

        Assert.True(ImplicitSteps.Fill(root, _ => [setup, Near]));

        Assert.Equal([EInteractionType.CreateGearset, EInteractionType.Interact], root.QuestSequence[0].Steps.Select(x => x.InteractionType));
        Assert.All(root.QuestSequence[0].Steps, x => Assert.Empty(x.CompletionQuestVariablesFlags));
    }

    [Fact]
    public void SetupAlone_DoesNotFill() =>
        Assert.False(ImplicitSteps.Fill(Root("""{"Sequence":1,"Steps":[]}"""),
            _ => [new StageTarget(EInteractionType.CreateGearset, 0, 140, default) { Setup = new QuestStep(EInteractionType.CreateGearset, null, null, 140) }]));

    [Theory]
    [InlineData("""{"Sequence":2}""", 0)]
    [InlineData("""{"Sequence":255}""", 1)]
    [InlineData("""{"Sequence":1,"Steps":[{"InteractionType":"None"}]}""", 1)]
    public void MissingOrWrittenSteps_Untouched(string json, int steps)
    {
        QuestRoot root = Root(json);

        Assert.True(ImplicitSteps.Fill(root, _ => [Near]));

        Assert.Equal(steps, root.QuestSequence[0].Steps.Count);
    }

    [Fact]
    public void NoTarget_ReportsUnfilled()
    {
        QuestRoot root = Root("""{"Sequence":2,"Steps":[]}""");

        Assert.False(ImplicitSteps.Fill(root, _ => []));
        Assert.Empty(root.QuestSequence[0].Steps);
    }

    [Fact]
    public void SeveralTargets_NearestFirst()
    {
        QuestRoot root = Root("""{"Sequence":1,"TerritoryId":140,"Steps":[{"InteractionType":"WalkTo","Position":[60,0,0]}]}""",
            """{"Sequence":2,"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [Near, Far]));

        Assert.Equal([(400u, 4), (300u, 8)], Flags(root));
    }

    [Fact]
    public void SeveralTargets_TodoBeforeDistance()
    {
        QuestRoot root = Root("""{"Sequence":1,"TerritoryId":140,"Steps":[{"InteractionType":"WalkTo","Position":[60,0,0]}]}""",
            """{"Sequence":2,"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [Near, Far with { Todo = 1 }]));

        Assert.Equal([(300u, 8), (400u, 4)], Flags(root));
    }

    [Fact]
    public void ShortEntry_MovesToStep()
    {
        QuestRoot root = Root("""{"Sequence":255,"DialogueChoices":[{"Type":"YesNo","Prompt":"TEXT_Q1"}],"NextQuestId":7,"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [Near]));

        QuestStep step = Assert.Single(root.QuestSequence[0].Steps);
        Assert.Single(step.DialogueChoices);
        Assert.Equal(new QuestId(7), step.NextQuestId);
        Assert.Empty(root.QuestSequence[0].DialogueChoices);
        Assert.Null(root.QuestSequence[0].NextQuestId);
    }

    [Fact]
    public void ShortPlace_ReplacesMarker()
    {
        QuestRoot root = Root("""{"Sequence":2,"Position":[7,8,9],"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [Near]));

        Assert.Equal(new Vector3(7, 8, 9), Assert.Single(root.QuestSequence[0].Steps).Position);
        Assert.Null(root.QuestSequence[0].Position);
    }

    [Theory]
    [InlineData(EInteractionType.Interact, true)]
    [InlineData(EInteractionType.Combat, false)]
    public void ShortBattle_StartsAtTalk(EInteractionType type, bool expected)
    {
        QuestRoot root = Root("""{"Sequence":2,"SinglePlayerDutyOptions":{"Enabled":true,"Index":1},"Steps":[]}""");

        Assert.Equal(expected, ImplicitSteps.Fill(root, _ => [Near with { Type = type }]));

        Assert.Equal(expected ? 1 : 0, root.QuestSequence[0].Steps
            .Count(x => x is { InteractionType: EInteractionType.SinglePlayerDuty, DataId: 300, SinglePlayerDutyIndex: 1 }));
    }

    [Fact]
    public void DutyTarget_StaysInLastZone()
    {
        QuestRoot root = Root("""{"Sequence":1,"TerritoryId":140,"Steps":[{"InteractionType":"WalkTo","Position":[60,0,0]}]}""",
            """{"Sequence":2,"Steps":[]}""");

        Assert.True(ImplicitSteps.Fill(root, _ => [new StageTarget(EInteractionType.Duty, 0, 0, default) { Duty = 92 }]));

        QuestStep step = Assert.Single(root.QuestSequence[1].Steps);
        Assert.Equal((null, null, 140u, 92u, true),
            (step.DataId, step.Position, step.TerritoryId, step.DutyOptions!.ContentFinderConditionId, step.DutyOptions.Enabled));
    }

    [Theory]
    [InlineData("""{"Sequence":2,"DialogueChoices":[{"Type":"YesNo"}],"Steps":[]}""")]
    [InlineData("""{"Sequence":2,"Position":[7,8,9],"Steps":[]}""")]
    [InlineData("""{"Sequence":2,"SinglePlayerDutyOptions":{"Enabled":true},"Steps":[]}""")]
    public void ShortEntryWithSeveralTargets_Unfilled(string json) =>
        Assert.False(ImplicitSteps.Fill(Root(json), _ => [Near, Far]));

    [Fact]
    public void CheckedQuests_HaveNoFile()
    {
        CheckedQuests listed = Listed();
        HashSet<string> files = [.. typeof(EmbeddedQuest).Assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith("QuestPaths/", StringComparison.Ordinal)).Select(x => new EmbeddedQuest(x).ShortName.Split('_', 2)[0])];

        Assert.NotEmpty(listed.Quests);
        Assert.DoesNotContain(listed.Quests.Keys, x => files.Contains(x.ToString(CultureInfo.InvariantCulture)));
        Assert.All(listed.NotInterruptible, x => Assert.True(listed.Quests.ContainsKey(x)));
        Assert.All(listed.NextQuests.Keys, x => Assert.True(listed.Quests.ContainsKey(x)));
    }

    [Fact]
    public void UnclearStage_IsUnfilled()
    {
        QuestRoot root = ImplicitSteps.EmptyRoot([0, 1]);

        Assert.False(ImplicitSteps.Fill(root, x => x == 0 ? [Near] : []));

        Assert.Equal([false, true], root.QuestSequence.Select(x => x.Unfilled));
    }

    private static CheckedQuests Listed()
    {
        using Stream stream = typeof(EmbeddedQuest).Assembly.GetManifestResourceStream(CheckedQuests.FileName)!;
        return CheckedQuests.Read(stream);
    }

    [GameDataFact]
    public void ShippedEmptySequences_AreFillable()
    {
        using var gameData = new QuestGameData(GameDataFixture.ResolveSqPackDirectory(
            Environment.GetEnvironmentVariable(GameDataFixture.GamePathEnvVar), GameDataFixture.FindInstalledSqPackDirectory)!);
        StageTargets stages = GameStages.Create(gameData);
        int checkedSequences = 0;
        foreach (string resource in typeof(EmbeddedQuest).Assembly.GetManifestResourceNames()
                     .Where(x => x.StartsWith("QuestPaths/", StringComparison.Ordinal) && x.EndsWith(".json", StringComparison.Ordinal)))
        {
            var embedded = new EmbeddedQuest(resource);
            if (!ushort.TryParse(embedded.ShortName.Split('_', 2)[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort id))
                continue;
            using Stream stream = embedded.OpenStream();
            var root = JsonSerializer.Deserialize<QuestRoot>(stream)!;
            Assert.True(ImplicitSteps.Fill(root, x => stages.For(id, x)), $"{embedded.ShortName}: game data can't fill its empty sequence");
            checkedSequences += root.QuestSequence.Count(x => x.FromGameData);
        }

        CheckedQuests listed = Listed();
        foreach (ushort id in listed.Quests.Keys)
        {
            QuestRoot root = listed.CreateRoot(id, stages.Stages(id));
            Assert.True(root.QuestSequence.Count > 0 && ImplicitSteps.Fill(root, x => stages.For(id, x)), $"{id}: game data can't fill this checked quest");
            checkedSequences += root.QuestSequence.Count;
        }

        Assert.True(checkedSequences > 15000, string.Create(CultureInfo.InvariantCulture, $"Only {checkedSequences} empty sequences were checked"));
    }

    private static IEnumerable<(uint, int)> Flags(QuestRoot root) =>
        root.QuestSequence[1].Steps.Select(x => (x.DataId!.Value, (int)x.CompletionQuestVariablesFlags[5]!.High!.Value));

    private static QuestRoot Root(params string[] sequences) =>
        new() { QuestSequence = [.. sequences.Select(x => JsonSerializer.Deserialize<QuestSequence>(x)!)] };
}
