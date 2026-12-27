using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class XyzMaterialSnapshotTests
{
    [Fact]
    public void EachMovePublishesTheAttachmentBeforeTheSeatSnapshotsAreCaptured()
    {
        var duel = Board("01639384", "89631139", "89631139");
        var host = duel.State.Cards.Single(c => c.Zone == DuelZone.ExtraDeck);
        var order = duel.State.Cards.Where(c => c.Zone == DuelZone.Monster).Select(c => c.InstanceId).Reverse().ToArray();
        var own = new SeatProjection(0);
        var other = new SeatProjection(1);
        int count = 0;
        duel.EventEmitted += fact =>
        {
            if (fact.Kind != DuelEventKind.Moved) return;
            var primary = own.ProjectPresentation(duel.State);
            var opponent = other.ProjectPresentation(duel.State);
            if (fact.To == DuelZone.Material)
            {
                Assert.True(fact.WasSummonMaterial);
                Assert.Equal(SummonMethod.Xyz, fact.MaterialMethod);
                Assert.Equal(order[count++], fact.Card.InstanceId);
                Assert.Equal(host.InstanceId, fact.After.HostInstanceId);
                Assert.Equal(count, fact.PresentCards.Single(c => c.Ref.InstanceId == host.InstanceId).MaterialCount);
                Assert.DoesNotContain(opponent.Cards, c => c.DefinitionId == host.DefinitionId);
                Assert.All(opponent.Cards.Where(c => c.Zone == DuelZone.Material), c => Assert.Empty(c.HostViewCardId));
            }
            else AssertStack(opponent, host.DefinitionId, 2);
            AssertStack(primary, host.DefinitionId, count);
        };

        var result = duel.Apply(new DuelCommand { Kind = DuelCommandKind.SpecialSummon, CardId = host.InstanceId, Cards = order });
        Assert.True(result.Accepted, result.Error);
        Assert.Equal(order, host.Materials);
        AssertStack(other.Project(duel.State), host.DefinitionId, 2);
    }

    [Theory]
    [InlineData("02530830", "")]
    [InlineData("39030163", "")]
    [InlineData("93039339", "93039339.overlay")]
    public void OverlayInheritsThePreviousStackInOrderWithoutMovingItTwice(string target, string procedure)
    {
        var duel = Board(target, "18963306", "89631139", "89631139");
        var host = duel.State.Cards.Single(c => c.Zone == DuelZone.ExtraDeck);
        var original = duel.State.Cards[0];
        var inherited = duel.State.Cards.Skip(1).Take(2).Reverse().ToArray();
        var context = new EffectContext(duel, 0, original.InstanceId);
        foreach (var card in inherited) context.AttachMaterial(card);
        if (procedure.Length > 0)
            context.AddEffect(new DuelEffectRecord { Kind = EffectRecordKind.OpponentExtraSummonWindow, Player = 0 });

        var result = duel.Apply(new DuelCommand { Kind = DuelCommandKind.SpecialSummon, CardId = host.InstanceId,
            AbilityId = procedure, Cards = new[] { original.InstanceId } });
        Assert.True(result.Accepted, result.Error);
        var move = Assert.Single(result.Events.Where(e => e.Kind == DuelEventKind.Moved && e.To == DuelZone.Material));
        Assert.Equal(2, move.Before.MaterialCount);
        Assert.Equal(0, move.After.MaterialCount);
        Assert.Equal(host.InstanceId, move.After.HostInstanceId);
        Assert.Equal(inherited.Select(c => c.InstanceId).Append(original.InstanceId), host.Materials);
        Assert.Equal(3, move.PresentCards.Single(c => c.Ref.InstanceId == host.InstanceId).MaterialCount);
        Assert.All(move.PresentCards.Where(c => c.Zone == DuelZone.Material), c => Assert.Equal(host.InstanceId, c.HostInstanceId));
        Assert.DoesNotContain(result.Events, e => e.To == DuelZone.Graveyard);
    }

    [Theory]
    [InlineData("93039339", "93039339.2", 1)]
    [InlineData("66011101", "66011101.1", 2)]
    public void CostMovesAreOrderedAndUseTheActualDestinationBeforeActivation(string id, string ability, int amount)
    {
        var duel = Board(id, "89631139", "89631139");
        var host = duel.State.Cards.Single(c => c.Zone == DuelZone.ExtraDeck);
        duel.State.Players[0].ExtraDeck.Clear();
        host.Zone = DuelZone.Monster;
        host.Position = CardPosition.FaceUpAttack;
        var context = new EffectContext(duel, 0, host.InstanceId);
        var first = duel.State.Cards[0];
        var second = duel.State.Cards[1];
        context.AttachMaterial(first);
        context.AttachMaterial(second);
        context.AddEffect(new DuelEffectRecord { Kind = EffectRecordKind.BanishOpponentGraveyard, Target = second.Ref });
        var cards = new[] { second.InstanceId, first.InstanceId }.Take(amount).ToArray();
        var result = duel.Apply(new DuelCommand { Kind = DuelCommandKind.Activate, CardId = host.InstanceId,
            AbilityId = ability, Cards = cards, TargetId = amount == 1 ? host.InstanceId : 0,
            Options = amount == 2 ? new[] { "double" } : Array.Empty<string>() });
        Assert.True(result.Accepted, result.Error);
        var moves = result.Events.TakeWhile(e => e.Kind != DuelEventKind.Activated).Where(e => e.From == DuelZone.Material).ToArray();
        Assert.Equal(cards, moves.Select(e => e.Card.InstanceId));
        Assert.Equal(DuelZone.Banished, moves[0].To);
        if (amount == 2) Assert.Equal(DuelZone.Graveyard, moves[1].To);
        for (int i = 0; i < amount; i++)
        {
            Assert.Equal(MoveCause.Cost, moves[i].Cause);
            Assert.Equal(host.InstanceId, moves[i].Before.HostInstanceId);
            Assert.Equal(0, moves[i].After.HostInstanceId);
            Assert.Equal(1 - i, moves[i].PresentCards.Single(c => c.Ref.InstanceId == host.InstanceId).MaterialCount);
        }
    }

    [Fact]
    public void ASpellRedirectedToBanishmentNeverBecomesAMaterial()
    {
        var duel = Board("63767246", "70368879");
        var spell = duel.State.Cards[0];
        spell.Zone = DuelZone.SpellTrap;
        spell.Position = CardPosition.FaceUp;
        var host = duel.State.Cards[1];
        duel.State.Players[0].ExtraDeck.Clear();
        host.Zone = DuelZone.Monster;
        host.Position = CardPosition.FaceUpAttack;
        var context = new EffectContext(duel, 0, host.InstanceId);
        context.AddEffect(new DuelEffectRecord { Kind = EffectRecordKind.BanishWhenLeavesField, Target = spell.Ref });
        context.AttachMaterial(spell);
        Assert.Equal(DuelZone.Banished, spell.Zone);
        Assert.Equal(0, spell.HostInstanceId);
        Assert.Empty(host.Materials);
    }

    static void AssertStack(DuelSeatSnapshot snapshot, string definition, int count)
    {
        var host = snapshot.Cards.Single(c => c.DefinitionId == definition);
        Assert.Equal(count, host.MaterialCount);
        var materials = snapshot.Cards.Where(c => c.Zone == DuelZone.Material).ToArray();
        Assert.Equal(count, materials.Length);
        Assert.All(materials, m => Assert.Equal(host.ViewCardId, m.HostViewCardId));
    }

    static DuelEngine Board(string extra, params string[] cards)
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord {
            MainDecks = new[] { cards, Array.Empty<string>() }, ExtraDecks = new[] { new[] { extra }, Array.Empty<string>() },
            OpeningHand = 0, Shuffle = false });
        duel.State.Phase = DuelPhase.Main1;
        duel.State.Window = TimingWindow.Open;
        duel.State.Players[0].Deck.Clear();
        int slot = 0;
        foreach (var card in duel.State.Cards.Where(c => c.Zone == DuelZone.Deck))
        {
            card.Zone = DuelZone.Monster;
            card.Slot = slot++;
            card.Position = CardPosition.FaceUpAttack;
        }
        return duel;
    }
}
