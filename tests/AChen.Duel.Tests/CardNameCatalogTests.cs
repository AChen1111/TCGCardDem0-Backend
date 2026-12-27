using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class CardNameCatalogTests
{
    [Fact]
    public void BlackGoatOffersOnlyMonstersFromThePlayableCatalogAndRejectsInjectedNames()
    {
        var cards = DuelCardCatalog.CreateDefault();
        var duel = new DuelEngine(cards, new DuelStartRecord {
            MainDecks = new[] { new[] { "49299410" }, new[] { "89631139" } }, OpeningHand = 1, Shuffle = false });
        var goat = duel.State.Cards.Single(c => c.DefinitionId == "49299410");
        var context = new EffectContext(duel, 0, goat.InstanceId);
        foreach (var ability in duel.Rules.Get(goat.DefinitionId).CreateAbilities())
        {
            var declaration = Assert.IsAssignableFrom<IActivationNameDeclaration>(ability);
            var offered = declaration.NameCandidates(context).ToArray();
            Assert.Equal(cards.Cards.Where(c => c.Kind == RuleCardKind.Monster).Select(c => c.OriginalNameId)
                .Distinct().OrderBy(id => id, StringComparer.Ordinal), offered);
            Assert.Contains("26077387", offered);
            Assert.DoesNotContain("46986414", offered);
            Assert.DoesNotContain("65681983", offered);
            foreach (var invalid in new[] { "46986414", "65681983", "14558128", "49299410" })
                Assert.Equal("INVALID_DECLARED_NAME", ability.ValidateActivation(context, new DuelCommand { NameId = invalid }));
        }
    }

    [Fact]
    public void ReplayFromAnExternalNameCatalogIsNotResimulatedUnderNewRules()
    {
        var cards = DuelCardCatalog.CreateDefault();
        var old = new DuelRulePackage("ocg-2026-10-03-v1", 1, cards.Fingerprint, "old-name-catalog", cards.BanlistFingerprint);
        var replay = new DuelReplayRecorder(old.Freeze(new DuelStartRecord())).Capture();
        Assert.Equal("RULE_PACKAGE_MISMATCH", DuelReplayRunner.Run(cards, replay).Error);
    }
}
