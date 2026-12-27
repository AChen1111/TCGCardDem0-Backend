using AChen.Duel.Core;

namespace AChen.Duel.Tests;

public sealed class GrantedAbilityTests
{
    const string Dragon = "89631139";
    const string Search = "00213326.1";
    const string Draw = "55144522.1";
    const string Boost = "22908820.2";

    static DuelEngine Create(bool main = true)
    {
        var deck = Enumerable.Repeat(Dragon, 40).ToArray();
        deck[3] = "55144522";
        deck[5] = "89943723";
        var engine = new DuelEngine(DuelCardCatalog.CreateDefault(), new DuelStartRecord
            { Shuffle = false, MainDecks = new[] { deck, Enumerable.Repeat(Dragon, 40).ToArray() } });
        if (main) while (engine.State.Phase != DuelPhase.Main1) Pass(engine);
        return engine;
    }

    static void Pass(DuelEngine engine) => Assert.True(engine.Apply(
        new DuelCommand { Kind = DuelCommandKind.Pass, Player = engine.State.WaitingSeat }).Accepted);

    [Fact]
    public void AGrantCannotBeUsedByAnotherCopyAndAnEnteredLinkCanResumeAfterRevocation()
    {
        var engine = Create();
        var ctx = new EffectContext(engine, 0, 1);
        var host = ctx.Card(2);
        long handle = ctx.GrantEffect(host, Search);
        var action = Assert.Single(engine.QueryLegalActions(0).Where(a => a.AbilityId.StartsWith(Search + "@")));
        Assert.Equal(host.Ref, action.Card);
        var command = new DuelCommand { Player = 0, Kind = DuelCommandKind.Activate,
            CardId = 3, AbilityId = action.AbilityId };
        Assert.Equal("EFFECT_NOT_AVAILABLE", engine.Apply(command).Error);
        command.CardId = host.InstanceId;
        Assert.True(engine.Apply(command).Accepted);
        Assert.True(ctx.RemoveEffect(handle));
        Pass(engine); Pass(engine);
        var decision = engine.State.PendingDecision;
        var choice = Assert.Single(decision.Options);
        Assert.True(engine.Apply(new DuelCommand { Kind = DuelCommandKind.Answer, Player = 0,
            DecisionId = decision.Id, Options = new[] { choice.Id } }).Accepted);
        Assert.Equal(DuelZone.Hand, ctx.Card(choice.Card.InstanceId).Zone);
        Assert.Empty(engine.State.Chain);
        Assert.DoesNotContain(engine.QueryLegalActions(0), a => a.AbilityId == action.AbilityId);
    }

    [Fact]
    public void GrantCopyAndRemoveAtomsAreScopedBySourceAndTargetGeneration()
    {
        var engine = Create();
        var ctx = new EffectContext(engine, 0, 1);
        var target = ctx.Card(2);
        void Execute(string op, DuelCardState card)
        {
            var handler = AtomCompiler.CompileAbility(Dragon, new AtomProgram
            {
                Id = Dragon + ".99", Zones = new[] { "Hand" },
                Targets = new[] { new AtomNode { Op = "Select", Subject = "OwnHand" } },
                Actions = new[] { new AtomNode { Op = op, Subject = "Target", Program = Draw,
                    Duration = op == "RemoveEffect" ? "" : "UntilLeaves" } }
            });
            handler.Resolve(ctx, new DuelChainLink { Targets = new List<CardRef> { card.Ref } });
        }
        Execute("GrantEffect", target);
        var other = new EffectContext(engine, 0, 3);
        long otherHandle = other.GrantEffect(target, Draw);
        Assert.False(ctx.RemoveEffect(otherHandle));
        Execute("CopyEffect", target);
        Execute("RemoveEffect", target);
        var grants = engine.State.Effects.Where(e => e.Kind == EffectRecordKind.GrantedAbility).ToArray();
        Assert.Contains(grants, e => e.Id == otherHandle && e.Target.Equals(target.Ref));
        Assert.Single(grants.Where(e => e.Target.Equals(ctx.SourceRef)));
        Assert.Equal(2, grants.Length);
        ctx.Move(target, DuelZone.Graveyard);
        ctx.Move(target, DuelZone.Hand);
        Assert.DoesNotContain(engine.QueryLegalActions(0), a => a.Card.Equals(target.Ref) && a.AbilityId.StartsWith(Draw + "@"));
        Assert.Contains(engine.QueryLegalActions(0), a => a.Card.Equals(ctx.SourceRef) && a.AbilityId.StartsWith(Draw + "@"));
        Assert.DoesNotContain(Create().QueryLegalActions(0), a => a.AbilityId.StartsWith(Draw + "@"));
    }

    [Fact]
    public void ContinuousGrantsRecomputeOnRemovalAndWhenTheSourceLeaves()
    {
        var engine = Create();
        var mover = new EffectContext(engine, 0, 3);
        var host = mover.Card(2);
        mover.Move(mover.Card(1), DuelZone.Monster, CardPosition.FaceUpAttack);
        mover.Move(host, DuelZone.Monster, CardPosition.FaceUpAttack);
        host.Slot = 1;
        var ctx = new EffectContext(engine, 0, 1);
        ctx.GrantEffect(host, Boost, requiresSource: true);
        long independent = ctx.GrantEffect(host, Boost);
        Assert.Equal(3400, host.CurrentAtk);
        Assert.True(ctx.RemoveEffect(independent));
        Assert.Equal(3200, host.CurrentAtk);
        mover.Move(ctx.Source, DuelZone.Graveyard);
        Pass(engine);
        Assert.Equal(3000, host.CurrentAtk);
        Assert.DoesNotContain(engine.State.Effects, e => e.ProgramId == Boost);
    }

    [Fact]
    public void AGrantedTriggerUsesItsOriginalPromptUntilTheTurnEnds()
    {
        var engine = Create(false);
        var ctx = new EffectContext(engine, 0, 1);
        var host = ctx.Card(2);
        ctx.Move(host, DuelZone.Monster, CardPosition.FaceUpAttack);
        ctx.Move(ctx.Card(3), DuelZone.Graveyard);
        const string program = "40908371.2";
        ctx.GrantEffect(host, program, engine.State.Turn);
        Pass(engine); Pass(engine);
        var offer = engine.State.PendingDecision;
        Assert.Contains(engine.Catalog.Get("40908371").Abilities.Single(x => x.Id == program).Text, offer.Prompt);
        Assert.True(engine.Apply(new DuelCommand { Kind = DuelCommandKind.Answer, Player = 0,
            DecisionId = offer.Id, Options = new[] { "no" } }).Accepted);
        for (int i = 0; i < 24 && engine.State.Turn == 1; i++) Pass(engine);
        Assert.Equal(2, engine.State.Turn);
        Assert.DoesNotContain(engine.State.Effects, e => e.ProgramId == program);
    }
}
