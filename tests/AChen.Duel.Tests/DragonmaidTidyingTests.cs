using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class DragonmaidTidyingTests
{
    const string Tidying = "57416183", Dragon = "89631139", Maid = "42055234", Belle = "73642296";

    [Fact]
    public void MustBeSetBeforeThisTurnAndBothTargetsAreDeclaredBeforeResponses()
    {
        var duel = Create(new[] { Tidying, Dragon }, new[] { Dragon, Belle });
        var trap = Put(duel, 0, DuelZone.Hand);
        var own = Put(duel, 1, DuelZone.Monster);
        var other = Put(duel, 2, DuelZone.Graveyard);
        Put(duel, 3, DuelZone.Hand);
        Assert.DoesNotContain(duel.QueryLegalActions(0), a => a.AbilityId == Tidying + ".1");
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.SetSpellTrap, CardId = trap.InstanceId });
        Assert.DoesNotContain(duel.QueryLegalActions(0), a => a.AbilityId == Tidying + ".1");

        duel.State.Turn++;
        duel.State.TurnPlayer = 1;
        duel.State.WaitingSeat = 0;
        var action = Assert.Single(duel.QueryLegalActions(0), a => a.AbilityId == Tidying + ".1");
        Assert.True(action.SelectionIsTarget);
        Assert.Equal(own.Ref, Assert.Single(action.SelectionCards));
        Assert.Equal(other.Ref, Assert.Single(action.Targets));
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, AbilityId = action.AbilityId,
            CardId = trap.InstanceId, Cards = new[] { own.InstanceId }, TargetId = other.InstanceId });
        var link = Assert.Single(duel.State.Chain);
        Assert.Empty(link.Costs);
        Assert.Contains(own.Ref, link.Targets);
        Assert.Contains(other.Ref, link.Targets);
        Assert.Contains(duel.QueryLegalActions(1), a => a.AbilityId == Belle + ".1");
        PassTwice(duel);
        Assert.Equal(DuelZone.Hand, own.Zone);
        Assert.Equal(DuelZone.Hand, other.Zone);
        Assert.Null(duel.State.PendingDecision);
    }

    [Fact]
    public void ChainedRemovalDoesNotRetargetAnotherDragonOrLeaveAnEmptyChoice()
    {
        var duel = Create(new[] { Tidying, Dragon, Dragon }, new[] { Dragon, "63356631", Belle });
        var trap = Put(duel, 0, DuelZone.SpellTrap);
        var own = Put(duel, 1, DuelZone.Monster);
        var spare = Put(duel, 2, DuelZone.Monster);
        spare.Slot = 1;
        var other = Put(duel, 3, DuelZone.Monster);
        var blast = Put(duel, 4, DuelZone.SpellTrap);
        var cost = Put(duel, 5, DuelZone.Hand);
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, AbilityId = Tidying + ".1",
            CardId = trap.InstanceId, Cards = new[] { own.InstanceId }, TargetId = other.InstanceId });
        Assert.DoesNotContain(duel.QueryLegalActions(1), a => a.AbilityId == Belle + ".1");
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, Player = 1, AbilityId = "63356631.1",
            CardId = blast.InstanceId, Cards = new[] { cost.InstanceId }, TargetId = own.InstanceId });
        PassTwice(duel);
        Assert.Equal(DuelZone.Deck, own.Zone);
        Assert.Equal(DuelZone.Monster, spare.Zone);
        Assert.Equal(DuelZone.Hand, other.Zone);
        Assert.Null(duel.State.PendingDecision);
    }

    [Fact]
    public void GraveyardCostIsPaidBeforeBelleAndBothEffectsShareTheirLimit()
    {
        var duel = Create(new[] { Tidying, Maid, Tidying, Dragon }, new[] { Belle, Dragon });
        var trap = Put(duel, 0, DuelZone.Graveyard);
        var maid = Put(duel, 1, DuelZone.Graveyard);
        Put(duel, 2, DuelZone.SpellTrap);
        Put(duel, 3, DuelZone.Monster);
        var belle = Put(duel, 4, DuelZone.Hand);
        Put(duel, 5, DuelZone.Monster);
        duel.State.TurnPlayer = 1;
        duel.State.Window = TimingWindow.FastResponse;
        var source = trap.Ref;
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, CardId = trap.InstanceId, AbilityId = Tidying + ".2" });
        Assert.Equal(source, Assert.Single(Assert.Single(duel.State.Chain).Costs));
        Assert.Equal(DuelZone.Banished, trap.Zone);
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, Player = 1, CardId = belle.InstanceId, AbilityId = Belle + ".1" });
        PassTwice(duel);
        Assert.Equal(DuelZone.Banished, trap.Zone);
        Assert.Equal(DuelZone.Graveyard, maid.Zone);
        Assert.Null(duel.State.PendingDecision);
        duel.State.WaitingSeat = 0;
        Assert.DoesNotContain(duel.QueryLegalActions(0), a => a.AbilityId == Tidying + ".1");
    }

    [Theory]
    [InlineData(DuelZone.Hand)]
    [InlineData(DuelZone.Graveyard)]
    public void SummonsInDefenseAndReturnsToHandAtEnd(DuelZone from)
    {
        var duel = Create(new[] { Tidying, Maid }, new[] { Dragon });
        var trap = Put(duel, 0, DuelZone.Graveyard);
        var maid = Put(duel, 1, from);
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.Activate, CardId = trap.InstanceId, AbilityId = Tidying + ".2" });
        PassTwice(duel);
        foreach (var kind in new[] { DecisionKind.ChooseCards, DecisionKind.ChooseZone })
        {
            var decision = duel.State.PendingDecision;
            Assert.Equal(kind, decision.Kind);
            Apply(duel, new DuelCommand { Kind = DuelCommandKind.Answer, DecisionId = decision.Id, Options = new[] { decision.Options[0].Id } });
        }
        Assert.Equal(DuelZone.Monster, maid.Zone);
        Assert.Equal(CardPosition.FaceUpDefense, maid.Position);
        PassTwice(duel);
        Apply(duel, new DuelCommand { Kind = DuelCommandKind.AdvancePhase, Phase = DuelPhase.End });
        PassTwice(duel);
        PassTwice(duel);
        Assert.Equal(DuelZone.Hand, maid.Zone);
    }

    static DuelEngine Create(string[] mine, string[] theirs)
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord {
            MainDecks = new[] { mine, theirs }, OpeningHand = 0, Shuffle = false });
        duel.State.Phase = DuelPhase.Main1;
        duel.State.Window = TimingWindow.Open;
        return duel;
    }

    static DuelCardState Put(DuelEngine duel, int index, DuelZone zone)
    {
        var card = duel.State.Cards[index];
        duel.State.Players[card.Owner].Deck.Remove(card.InstanceId);
        card.Zone = zone;
        card.Position = zone == DuelZone.Monster ? CardPosition.FaceUpAttack :
            zone == DuelZone.Graveyard ? CardPosition.FaceUp : CardPosition.FaceDown;
        return card;
    }

    static void PassTwice(DuelEngine duel)
    {
        for (int i = 0; i < 2; i++)
            Apply(duel, new DuelCommand { Kind = DuelCommandKind.Pass, Player = duel.State.WaitingSeat });
    }

    static void Apply(DuelEngine duel, DuelCommand command)
    {
        var result = duel.Apply(command);
        Assert.True(result.Accepted, result.Error);
    }
}
