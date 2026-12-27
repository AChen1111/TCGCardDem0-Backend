using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class SolemnJudgmentTests
{
    [Fact]
    public void NegatedXyzSummonReleasesMaterialsWithoutCountingAsAnOnFieldXyzDestruction()
    {
        var duel = Create(new[] { "89631139", "89631139" }, new[] { "01639384", "63767246" });
        var host = duel.State.Cards.Single(c => c.DefinitionId == "01639384");
        var watcher = duel.State.Cards.Single(c => c.DefinitionId == "63767246");
        duel.State.Players[0].ExtraDeck.Remove(watcher.InstanceId);
        watcher.Zone = DuelZone.Monster; watcher.Position = CardPosition.FaceUpAttack; watcher.Slot = 2;
        var materials = duel.State.Cards.Where(c => c.Zone == DuelZone.Hand).ToArray();
        for (int i = 0; i < materials.Length; i++)
        {
            materials[i].Zone = DuelZone.Monster;
            materials[i].Position = CardPosition.FaceUpAttack;
            materials[i].Slot = i;
        }

        var summon = duel.Apply(new DuelCommand { Kind = DuelCommandKind.SpecialSummon, CardId = host.InstanceId,
            Cards = materials.Select(c => c.InstanceId).ToArray() });
        Assert.True(summon.Accepted, summon.Error);
        Assert.Equal(2, host.Materials.Count);
        var resolution = NegateSummon(duel, host);
        var destroyed = Assert.Single(resolution.Events.Where(e => e.Kind == DuelEventKind.Destroyed));
        Assert.Equal(DuelZone.ExtraDeck, destroyed.Before.Zone);
        Assert.Equal(CardPosition.FaceDown, destroyed.Before.Position);
        Assert.Equal(DuelZone.Graveyard, destroyed.After.Zone);
        Assert.Equal(host.Ref, destroyed.Card);
        Assert.False(destroyed.After.ProperlySummoned);
        Assert.False(duel.CanSpecialSummonConditions(host, 0));
        Assert.Empty(host.Materials);
        var moves = resolution.Events.Where(e => e.Kind == DuelEventKind.Moved && e.From == DuelZone.Material).ToArray();
        Assert.Equal(materials.Select(c => c.InstanceId), moves.Select(e => e.Card.InstanceId));
        Assert.All(moves, move =>
        {
            Assert.Equal(MoveCause.Rule, move.Cause);
            Assert.Equal(DuelZone.Graveyard, move.To);
            Assert.Equal(host.InstanceId, move.Before.HostInstanceId);
            Assert.Equal(0, move.After.HostInstanceId);
        });
        // No.38 不能把未成功召唤的怪兽当作已在场上表侧被破坏的超量怪兽。
        Assert.Null(duel.State.PendingDecision);
        Assert.Empty(duel.State.PendingTriggers);
    }

    [Fact]
    public void NegatedAlternativeWhiteDragonCannotBeRevivedByReturnOfTheDragonLords()
    {
        var duel = Create(new[] { "38517737", "89631139", "06853254" }, Array.Empty<string>());
        var alternative = duel.State.Cards[0];
        var summon = duel.Apply(new DuelCommand { Kind = DuelCommandKind.SpecialSummon, CardId = alternative.InstanceId,
            AbilityId = "38517737.summon", Cards = new[] { duel.State.Cards[1].InstanceId } });
        Assert.True(summon.Accepted, summon.Error);
        NegateSummon(duel, alternative);
        Assert.False(alternative.ProperlySummoned);
        Pass(duel); Pass(duel);
        Assert.Equal(TimingWindow.Open, duel.State.Window);
        Assert.DoesNotContain(duel.QueryLegalActions(0), action => action.AbilityId == "06853254.1");
    }

    [Fact]
    public void NegatedFlipRetainsTheMonstersPriorSummonHistory()
    {
        var duel = Create(new[] { "38517737", "06853254" }, Array.Empty<string>());
        var dragon = duel.State.Cards[0];
        dragon.Zone = DuelZone.Monster; dragon.Position = CardPosition.FaceDownDefense;
        dragon.ProperlySummoned = true; dragon.SummonMethod = SummonMethod.Procedure;
        Assert.True(duel.Apply(new DuelCommand { Kind = DuelCommandKind.ChangePosition, CardId = dragon.InstanceId }).Accepted);
        NegateSummon(duel, dragon);
        Assert.True(dragon.ProperlySummoned);
        Assert.Equal(SummonMethod.Procedure, dragon.SummonMethod);
        Pass(duel); Pass(duel);
        Assert.Contains(duel.QueryLegalActions(0), a => a.AbilityId == "06853254.1" && a.Targets.Contains(dragon.Ref));
    }

    static DuelEngine Create(string[] hand, string[] extra)
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord {
            MainDecks = new[] { hand, new[] { "41420027" } }, ExtraDecks = new[] { extra, Array.Empty<string>() },
            Shuffle = false, OpeningHand = 0 });
        foreach (var player in duel.State.Players) player.Deck.Clear();
        foreach (var card in duel.State.Cards.Where(c => c.Zone == DuelZone.Deck))
            card.Zone = card.Owner == 0 ? DuelZone.Hand : DuelZone.SpellTrap;
        duel.State.Phase = DuelPhase.Main1; duel.State.Window = TimingWindow.Open;
        return duel;
    }

    static DuelStepResult NegateSummon(DuelEngine duel, DuelCardState card)
    {
        Assert.Equal(card.InstanceId, duel.State.PendingSummonId);
        var trap = duel.State.Cards.Single(c => c.DefinitionId == "41420027");
        var active = duel.Apply(new DuelCommand { Kind = DuelCommandKind.Activate, CardId = trap.InstanceId,
            AbilityId = "41420027.1", Player = 1 });
        Assert.True(active.Accepted, active.Error);
        Assert.Equal(4000, duel.State.Players[1].LifePoints);
        var source = trap.Ref;
        Pass(duel);
        var result = Pass(duel);
        Assert.Equal(0, duel.State.PendingSummonId);
        Assert.Null(duel.State.PendingSummonBefore);
        Assert.DoesNotContain(duel.State.TurnFacts, e => e.Kind == DuelEventKind.Summoned && e.Card.InstanceId == card.InstanceId);
        Assert.Equal(DuelZone.Graveyard, card.Zone);
        Assert.Contains(result.Events, e => e.Kind == DuelEventKind.Destroyed && e.Card.Equals(card.Ref)
            && e.Cause == MoveCause.Effect && e.EffectPlayer == 1 && e.EffectSource.Equals(source));
        return result;
    }

    static DuelStepResult Pass(DuelEngine duel)
    {
        var result = duel.Apply(new DuelCommand { Kind = DuelCommandKind.Pass, Player = duel.State.WaitingSeat });
        Assert.True(result.Accepted, result.Error);
        return result;
    }
}
