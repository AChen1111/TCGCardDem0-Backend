using System.Text.Json.Nodes;
using AChen.Configuration;
using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class AtomicRuleContractTests
{
    const string Upstart = "70368879";
    const string TradeIn = "38120068";
    const string BlueEyes = "89631139";
    const string Ash = "14558127";

    static Dictionary<string, string> Sources() =>
        Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "GameConfig", "Effects"), "*.json")
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path)!, File.ReadAllText, StringComparer.Ordinal);

    [Fact]
    public void ShippedTablesMatchTheAuthoredProgramsAndRejectAStalePrintedCatalog()
    {
        var files = new[] { "duel-catalog", "duel-effects", "duel-summon" }
            .ToDictionary(key => key, key => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "GameConfig", key + ".bytes")));
        var packaged = DuelCardCatalog.FromTables(files);
        Assert.Equal(DuelCardCatalog.FromEffects(Sources()).EffectFingerprint, packaged.EffectFingerprint);
        var table = BinaryTable.Decode(files["duel-catalog"]);
        int id = table.Column("CardId", "string"), definition = table.Column("Definition", "string");
        var row = table.Rows.Single(r => (string)r[id] == BlueEyes);
        var data = JsonNode.Parse((string)row[definition])!;
        data["attack"] = data["attack"]!.GetValue<int>() + 1;
        row[definition] = data.ToJsonString();
        files["duel-catalog"] = table.Encode();
        Assert.Throws<FormatException>(() => DuelCardCatalog.FromTables(files));
        Assert.Equal(3000, packaged.Get(BlueEyes).Attack);
    }

    [Fact]
    public void EditingOneProgramChangesFutureGamesOnlyAndInvalidatesTheOldReplayForTheNewPackage()
    {
        var source = Sources();
        var old = DuelCardCatalog.FromEffects(source);
        var oldPackage = DuelRulePackage.CreateDefault(old);
        var start = oldPackage.Freeze(new DuelStartRecord
        {
            MainDecks = [[Upstart, BlueEyes, BlueEyes, BlueEyes], [BlueEyes, BlueEyes]],
            OpeningHand = 1, Shuffle = false
        });
        var existing = new DuelEngine(old, start);
        var replay = new DuelReplayRecorder(start, existing.State).Capture();
        var config = JsonNode.Parse(source[Upstart])!;
        source[Upstart] = config.ToJsonString();
        Assert.Equal(old.EffectFingerprint, DuelCardCatalog.FromEffects(source).EffectFingerprint);
        config["programs"]![0]!["Actions"]![1]!["Value"] = 375;
        source[Upstart] = config.ToJsonString();
        var edited = DuelCardCatalog.FromEffects(source);
        var editedPackage = DuelRulePackage.CreateDefault(edited);
        Assert.NotEqual(oldPackage.Fingerprint, editedPackage.Fingerprint);
        Assert.Equal("RULE_PACKAGE_MISMATCH", DuelReplayRunner.Run(edited, replay).Error);
        Assert.True(DuelReplayRunner.Run(old, replay).Verified);

        static void ResolveTwice(DuelEngine engine, int recovered)
        {
            var card = engine.State.Cards.Single(c => c.DefinitionId == Upstart);
            var ability = engine.Abilities.Get(Upstart + ".1");
            var context = new EffectContext(engine, 0, card.InstanceId);
            var chain = new DuelChainLink { Source = card.Ref, Player = 0, AbilityId = ability.AbilityId };
            ability.Resolve(context, chain);
            ability.Resolve(context, chain);
            Assert.Equal(8000 + recovered, engine.State.Players[1].LifePoints);
            Assert.Equal(2, engine.State.Players[0].Deck.Count);
        }
        ResolveTwice(new DuelEngine(edited, editedPackage.Freeze(start)), 375);
        ResolveTwice(existing, 1000);
    }

    [Fact]
    public void DiscardPaidAtActivationSurvivesAnAshResponseThatCancelsTheDraw()
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord
        {
            MainDecks = [[TradeIn, BlueEyes, BlueEyes, BlueEyes], [Ash, BlueEyes, BlueEyes, BlueEyes]],
            OpeningHand = 2, Shuffle = false
        });
        for (int i = 0; i < 4; i++) Pass();
        var spell = duel.State.Cards.Single(c => c.DefinitionId == TradeIn);
        var discard = duel.State.Cards.Single(c => c.Owner == 0 && c.Zone == DuelZone.Hand && c.DefinitionId == BlueEyes);
        var ash = duel.State.Cards.Single(c => c.DefinitionId == Ash);
        var activation = duel.Apply(new DuelCommand
        {
            Player = 0, Kind = DuelCommandKind.Activate, AbilityId = TradeIn + ".1",
            CardId = spell.InstanceId, Cards = [discard.InstanceId]
        });
        Assert.True(activation.Accepted, activation.Error);
        Assert.Equal(DuelZone.Graveyard, discard.Zone);
        Assert.True(Assert.Single(duel.State.Chain).Categories.HasFlag(EffectCategories.AddFromDeckToHand));
        Assert.Single(duel.QueryLegalActions(1).Where(a => a.AbilityId == Ash + ".1"));
        var response = duel.Apply(new DuelCommand
        {
            Player = 1, Kind = DuelCommandKind.Activate, AbilityId = Ash + ".1", CardId = ash.InstanceId
        });
        Assert.True(response.Accepted, response.Error);
        Pass();
        Pass();
        Assert.Empty(duel.State.Chain);
        Assert.Equal(DuelZone.Graveyard, discard.Zone);
        Assert.Equal(DuelZone.Graveyard, ash.Zone);
        Assert.Equal(2, duel.State.Players[0].Deck.Count);
        void Pass() => Assert.True(duel.Apply(new DuelCommand
            { Kind = DuelCommandKind.Pass, Player = duel.State.WaitingSeat }).Accepted);
    }

    [Theory]
    [InlineData("yes", 8375)]
    [InlineData("no", 8000)]
    public void OptionalStepResumesOneChainLinkAndReplaysWithoutDrawingTwice(string answer, int expectedLife)
    {
        var source = Sources();
        var config = JsonNode.Parse(source[Upstart])!;
        config["programs"]![0]!["Actions"] = JsonNode.Parse("""
            [
              {"Op":"Draw","Subject":"Self","Value":1},
              {"Op":"Ask","Prompt":"是否回复？"},
              {"Op":"RecoverLP","Subject":"Self","Value":375,"Condition":"Accepted"}
            ]
            """);
        source[Upstart] = config.ToJsonString();
        var catalog = DuelCardCatalog.FromEffects(source);
        var start = DuelRulePackage.CreateDefault(catalog).Freeze(new DuelStartRecord
        {
            MainDecks = [[Upstart, BlueEyes, BlueEyes], [BlueEyes, BlueEyes]],
            OpeningHand = 1, Shuffle = false
        });
        var duel = new DuelEngine(catalog, start);
        var replay = new DuelReplayRecorder(start, duel.State);
        void Apply(DuelCommand command)
        {
            var result = duel.Apply(command);
            Assert.True(result.Accepted, result.Error);
            replay.Append(command, result, DuelStateDigest.Compute(duel.State));
        }
        void Pass() => Apply(new DuelCommand { Kind = DuelCommandKind.Pass, Player = duel.State.WaitingSeat });
        for (int i = 0; i < 4; i++) Pass();
        var spell = duel.State.Cards.Single(c => c.DefinitionId == Upstart);
        Apply(new DuelCommand { Kind = DuelCommandKind.Activate, Player = 0, CardId = spell.InstanceId, AbilityId = Upstart + ".1" });
        Pass();
        Pass();
        var decision = Assert.IsType<DuelDecision>(duel.State.PendingDecision);
        Assert.Equal(DecisionKind.YesNo, decision.Kind);
        Assert.Single(duel.State.Chain);
        Assert.Single(duel.State.Players[0].Deck);
        Apply(new DuelCommand { Kind = DuelCommandKind.Answer, Player = 0, DecisionId = decision.Id, Options = [answer] });
        Assert.Empty(duel.State.Chain);
        Assert.Single(duel.State.Players[0].Deck);
        Assert.Equal(expectedLife, duel.State.Players[0].LifePoints);
        Assert.True(DuelReplayRunner.Run(catalog, replay.Capture()).Verified);
    }

    [Fact]
    public void DuplicateContinuousProgramsAndLegacyNativeDeclarationsAreRejected()
    {
        const string sunrise = "22908820";
        var source = Sources();
        var config = JsonNode.Parse(source[sunrise])!;
        var programs = config["programs"]!.AsArray();
        var continuous = programs.Single(p => p!["Id"]!.GetValue<string>() == sunrise + ".2")!;
        programs.Add(continuous.DeepClone());
        source[sunrise] = config.ToJsonString();
        Assert.Contains(sunrise, Assert.Throws<FormatException>(() => DuelCardCatalog.FromEffects(source)).Message);
        programs.RemoveAt(programs.Count - 1);
        config["native"] = new JsonArray(sunrise + ".2");
        source[sunrise] = config.ToJsonString();
        Assert.Contains(sunrise, Assert.Throws<FormatException>(() => DuelCardCatalog.FromEffects(source)).Message);
    }

    [Theory]
    [InlineData("yes", DuelZone.Graveyard)]
    [InlineData("no", DuelZone.Monster)]
    public void AnExtendedActionObeysThePlayersAnswerBeforeTributing(string answer, DuelZone expected)
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord
        {
            MainDecks = [[Upstart, BlueEyes], [BlueEyes, BlueEyes]], OpeningHand = 2, Shuffle = false
        });
        var spell = duel.State.Cards.Single(c => c.DefinitionId == Upstart);
        var monster = duel.State.Cards.Single(c => c.DefinitionId == BlueEyes && c.Owner == 0);
        monster.Zone = DuelZone.Monster;
        monster.Position = CardPosition.FaceUpAttack;
        var program = new AtomProgram
        {
            Id = Upstart + ".1", Zones = ["Hand"],
            Actions =
            [
                new() { Op = "Ask", Prompt = "是否解放？" },
                new() { Op = "Tribute", Subject = "OwnMonsters", Condition = "Accepted" }
            ]
        };
        var ability = AtomCompiler.CompileAbility(Upstart, program);
        var link = new DuelChainLink { Player = 0, Source = spell.Ref, AbilityId = program.Id };
        var context = new EffectContext(duel, 0, spell.InstanceId);
        ability.Resolve(context, link);
        Assert.Equal(DecisionKind.YesNo, duel.State.PendingDecision.Kind);
        Assert.Equal(DuelZone.Monster, monster.Zone);
        link.Answers.Add(answer);
        duel.State.PendingDecision = null;
        ability.Resolve(context, link);
        Assert.Equal(expected, monster.Zone);
    }

    [Theory]
    [InlineData("Self", 11, false)]
    [InlineData("Self", 12, true)]
    [InlineData("Opponent", 1, false)]
    [InlineData("Opponent", 2, true)]
    public void MandatoryDrawsShareThePlayersRemainingDeckWithPriorSteps(string player, int remaining, bool allowed)
    {
        var program = new AtomProgram
        {
            Id = Upstart + ".1", Zones = ["Hand"],
            Costs = player == "Self" ? [new() { Op = "BanishTopFaceDown", Subject = "OwnDeck", Value = 10 }] : [],
            Actions =
            [
                new() { Op = "Draw", Subject = player, Value = 1 },
                new() { Op = "Draw", Subject = player, Value = 1, Condition = "Always" }
            ]
        };
        var deck = Enumerable.Repeat(BlueEyes, remaining).ToArray();
        var start = new DuelStartRecord
        {
            MainDecks = [deck.Prepend(Upstart).ToArray(), deck.Prepend(BlueEyes).ToArray()],
            OpeningHand = 1, Shuffle = false
        };
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), start);
        var source = duel.State.Cards.Single(c => c.DefinitionId == Upstart);
        var ability = AtomCompiler.CompileAbility(Upstart, program);
        Assert.Equal(allowed, ability.CanActivate(new EffectContext(duel, 0, source.InstanceId)));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("negative")]
    [InlineData("no-steps")]
    [InlineData("foreign-id")]
    [InlineData("missing-target")]
    [InlineData("missing-selection")]
    [InlineData("bad-filter")]
    [InlineData("invalid-continuous")]
    [InlineData("unanswered")]
    [InlineData("undestroyed")]
    [InlineData("no-target-attack")]
    [InlineData("missing-destruction-result")]
    [InlineData("conditional-selection")]
    public void InvalidProgramsAreRejectedAtCompileTime(string problem)
    {
        var draw = new AtomNode { Op = "Draw", Subject = "Self", Value = 1 };
        var program = new AtomProgram { Id = Upstart + ".1", Zones = ["Hand"], Actions = [draw] };
        switch (problem)
        {
            case "unknown": draw.Op = "Unknown"; break;
            case "negative": draw.Value = -1; break;
            case "no-steps": program.Actions = []; break;
            case "foreign-id": program.Id = TradeIn + ".1"; break;
            case "missing-target": program.Actions = [new() { Op = "Destroy", Subject = "Target" }]; break;
            case "missing-selection": program.Actions = [new() { Op = "Destroy", Subject = "Selected" }]; break;
            case "bad-filter": program.Conditions = [new() { Op = "Exists", Subject = "OwnDeck", Filter = "Level=x" }]; break;
            case "invalid-continuous": program.Kind = "Continuous"; program.Zones = ["Monster"]; break;
            case "unanswered": draw.Condition = "Accepted"; break;
            case "undestroyed": draw.Condition = "Destroyed"; break;
            case "no-target-attack": draw.Op = "Damage"; draw.ValueFrom = "TargetAttack"; break;
            case "missing-destruction-result": draw.Op = "Damage"; draw.ValueFrom = "DestroyedOriginalAttack"; break;
            case "conditional-selection":
                program.Actions =
                [
                    new() { Op = "Ask" },
                    new() { Op = "Select", Subject = "Field", Condition = "Accepted" },
                    new() { Op = "Destroy", Subject = "Selected" }
                ];
                break;
        }
        Assert.Throws<FormatException>(() => AtomCompiler.Validate(Upstart, program));
    }
}
