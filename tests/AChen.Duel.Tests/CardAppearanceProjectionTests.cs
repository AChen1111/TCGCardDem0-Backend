using System.Text.Json;
using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class CardAppearanceProjectionTests
{
    const string Ash = "14558127";
    const string Variant = "14558128";
    const string BlueEyes = "89631139";

    static DuelStartRecord Start() => new()
    {
        MainDecks = [[Ash, Ash, BlueEyes], [BlueEyes, BlueEyes, BlueEyes]],
        MainAppearances = [[new(Ash, 0), new(Variant, 1), new(BlueEyes, 0)], []],
        ExtraDecks = [["41232647"], []],
        ExtraAppearances = [[new("41232648", 0)], []],
        OpeningHand = 2,
        Shuffle = false
    };

    [Theory]
    [InlineData(DuelCommandKind.SetMonster, false)]
    [InlineData(DuelCommandKind.NormalSummon, true)]
    public void CardAndMoveEventUseTheAppearanceOfTheExactCopyOnlyWhenVisible(DuelCommandKind action, bool visible)
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), Start());
        var owner = new SeatProjection(0);
        var other = new SeatProjection(1);
        var opening = owner.Project(duel.State);
        Assert.Contains(opening.Cards, c => c.DefinitionId == Ash && c.ArtId == Ash && c.Rarity == 0);
        Assert.Contains(opening.Cards, c => c.DefinitionId == Ash && c.ArtId == Variant && c.Rarity == 1);
        Assert.DoesNotContain(JsonSerializer.Serialize(Variant), JsonSerializer.Serialize(other.Project(duel.State)));

        for (int i = 0; i < 4; i++)
            Assert.True(duel.Apply(new DuelCommand { Kind = DuelCommandKind.Pass, Player = duel.State.WaitingSeat }).Accepted);
        var selected = duel.State.Cards.Single(c => c.ArtId == Variant);
        var result = duel.Apply(new DuelCommand { Kind = action, Player = 0, CardId = selected.InstanceId, Slot = 1 });
        Assert.True(result.Accepted, result.Error);
        var own = owner.Project(duel.State);
        Assert.Equal(Variant, own.Cards.Single(c => c.Zone == DuelZone.Monster).ArtId);
        Assert.Equal(Ash, own.Cards.Single(c => c.Zone == DuelZone.Hand).ArtId);
        var card = other.Project(duel.State).Cards.Single(c => c.Zone == DuelZone.Monster);
        var events = other.ProjectEvents(result.Events);
        var move = events.Single(e => e.Kind == DuelEventKind.Moved);
        Assert.Equal(visible ? Ash : "", card.DefinitionId);
        Assert.Equal(visible ? Variant : "", card.ArtId);
        Assert.Equal(visible ? 1 : 0, card.Rarity);
        Assert.Equal(card.ArtId, move.ArtId);
        Assert.Equal(card.Rarity, move.Rarity);
        if (visible)
        {
            Assert.Equal(Variant, move.Origin!.ArtId);
            Assert.Equal(1, move.Origin.Rarity);
        }
        else
        {
            Assert.Null(move.Origin);
            Assert.DoesNotContain(JsonSerializer.Serialize(Variant), JsonSerializer.Serialize(events));
        }
    }

    [Fact]
    public void ReturningAPublicCopyToHandDoesNotLinkTheHiddenMoveToTheOldArtwork()
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), Start());
        var target = duel.State.Cards.Single(c => c.ArtId == Variant);
        target.Zone = DuelZone.Monster;
        target.Position = CardPosition.FaceUpAttack;
        var other = new SeatProjection(1);
        var former = other.Project(duel.State).Cards.Single(c => c.Zone == DuelZone.Monster);
        Assert.Equal(Variant, former.ArtId);
        var events = new List<DuelEvent>();
        duel.EventEmitted += events.Add;
        new EffectContext(duel, 0, target.InstanceId).Move(target, DuelZone.Hand, CardPosition.FaceDown);
        var hidden = other.ProjectEvents(events).Single(e => e.Kind == DuelEventKind.Moved);
        Assert.Empty(hidden.PreviousViewCardId);
        Assert.Empty(hidden.ViewCardId);
        Assert.Empty(hidden.DefinitionId);
        Assert.Empty(hidden.ArtId);
        Assert.Equal(0, hidden.Rarity);
        Assert.Null(hidden.Origin);
        Assert.DoesNotContain(other.ProjectPresentation(duel.State).Cards, c => c.ViewCardId == former.ViewCardId);
        var own = new SeatProjection(0).ProjectEvents(events).Single(e => e.Kind == DuelEventKind.Moved);
        Assert.Equal(Variant, own.ArtId);
        Assert.Equal(1, own.Rarity);
    }

    [Fact]
    public void SelectionDoesNotExposeTheArtworkOfAnOpponentsFaceDownCard()
    {
        var duel = new DuelEngine(DuelCardCatalog.CreateDefault(), Start());
        var target = duel.State.Cards.Single(c => c.ArtId == Variant);
        target.Zone = DuelZone.Monster;
        target.Position = CardPosition.FaceDownDefense;
        duel.State.PendingDecision = new DuelDecision
        {
            Id = 1, Player = 1, Kind = DecisionKind.ChooseCards, Min = 1, Max = 1,
            Options = [new DecisionOption { Id = "chosen", HasCard = true, Card = target.Ref, Label = Variant }]
        };
        var projection = new SeatProjection(1);
        var hidden = projection.Project(duel.State);
        var option = Assert.Single(hidden.Decision.Options);
        Assert.Empty(option.DefinitionId);
        Assert.Empty(option.ArtId);
        Assert.Equal(0, option.Rarity);
        Assert.DoesNotContain(JsonSerializer.Serialize(Variant), JsonSerializer.Serialize(hidden));

        target.Position = CardPosition.FaceUpAttack;
        duel.State.Revision++;
        var revealed = Assert.Single(projection.Project(duel.State).Decision.Options);
        Assert.Equal(Variant, revealed.ArtId);
        Assert.Equal(1, revealed.Rarity);
        Assert.Empty(option.ArtId);
    }

    [Fact]
    public void ReplayRetainsAppearanceWithoutChangingGameplayDigestAndReadsLegacyDecks()
    {
        var catalog = DuelCardCatalog.CreateDefault();
        var package = DuelRulePackage.CreateDefault(catalog);
        var original = Start();
        var start = package.Freeze(original);
        original.MainAppearances[0][1] = new(Ash, 0);
        original.ExtraAppearances[0][0] = new("41232647", 0);
        var duel = new DuelEngine(catalog, start);
        var legacy = new DuelEngine(catalog, package.Freeze(new DuelStartRecord
        {
            MainDecks = original.MainDecks, ExtraDecks = original.ExtraDecks, OpeningHand = 2, Shuffle = false
        }));
        Assert.All(legacy.State.Cards, c => { Assert.Equal(c.DefinitionId, c.ArtId); Assert.Equal(0, c.Rarity); });
        Assert.Equal(DuelStateDigest.Compute(legacy.State), DuelStateDigest.Compute(duel.State));
        var recorder = new DuelReplayRecorder(start, duel.State);
        var command = new DuelCommand { Kind = DuelCommandKind.Surrender, Player = 0 };
        recorder.Append(command, duel.Apply(command), DuelStateDigest.Compute(duel.State));
        start.MainAppearances[0][1] = new(Ash, 0);
        start.ExtraAppearances[0][0] = new("41232647", 0);
        var replay = recorder.Capture();
        Assert.Equal(Variant, replay.Start.MainAppearances[0][1].ArtId);
        Assert.Equal(1, replay.Start.MainAppearances[0][1].Rarity);
        Assert.Equal("41232648", replay.Start.ExtraAppearances[0][0].ArtId);
        Assert.True(DuelReplayRunner.Run(catalog, replay).Verified);
    }
}
