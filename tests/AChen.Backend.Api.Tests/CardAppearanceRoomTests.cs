using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AChen.Backend.Api.Data;
using AChen.Backend.Api.Features.Duels;
using AChen.Backend.Api.Features.Players;
using AChen.Backend.Api.Infrastructure;
using AChen.Duel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AChen.Backend.Api.Tests;

public sealed class CardAppearanceRoomTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    const string Ash = "14558127";
    const string Alternate = "14558128";
    const string House = "41232647";
    const string AlternateHouse = "41232648";

    static DuelDeckRequest Deck()
    {
        var main = DuelCardCatalog.CreateDefault().Cards
            .Where(c => !c.IsExtra && c.CardId != Ash && c.MaxCopies > 0)
            .DistinctBy(c => c.OriginalNameId)
            .Take(38).Select(c => c.CardId).Prepend(Ash).Prepend(Ash).ToArray();
        var art = main.Select(id => new DuelAppearance(id, 0)).ToArray();
        art[1] = new(Alternate, 1);
        return new DuelDeckRequest(main, [House])
        {
            MainAppearances = art,
            ExtraAppearances = [new(AlternateHouse, 0)]
        };
    }

    [Fact]
    public void MismatchedOrInvalidAppearancesCannotOverwriteTheSubmittedCopies()
    {
        var service = new DuelRoomService(TimeProvider.System);
        var host = Guid.NewGuid();
        var room = service.Create(host);
        var deck = Deck();
        service.SubmitDeck(host, room.Id, deck);
        void Reject(DuelDeckRequest invalid)
        {
            var error = Assert.Throws<ApiException>(() => service.SubmitDeck(host, room.Id, invalid));
            Assert.Equal(422, error.StatusCode);
            Assert.Equal("INVALID_DUEL_DECK", error.Code);
        }
        Reject(deck with { MainAppearances = deck.MainAppearances[..^1] });
        Reject(deck with { ExtraAppearances = [new(Alternate, 0)] });
        Reject(deck with { ExtraAppearances = [new(House, 5)] });
        deck.MainAppearances[1] = new(Ash, -1);
        Reject(deck);
        var saved = service.Get(host, room.Id).Deck!;
        Assert.Equal(Alternate, saved.MainAppearances[1].ArtId);
        Assert.Equal(1, saved.MainAppearances[1].Rarity);
        Assert.Equal(AlternateHouse, saved.ExtraAppearances.Single().ArtId);
    }

    [Fact]
    public async Task ModernDeckAndLegacyGuestKeepCosmeticsPrivateAcrossReconnectAndReplay()
    {
        using var host = await Register();
        using var guest = await Register();
        var rooms = factory.Services.GetRequiredService<DuelRoomService>();
        using var result = await host.PostAsync("/api/duel/rooms", null);
        var room = (await result.Content.ReadFromJsonAsync<DuelRoomView>())!;
        (await guest.PostAsJsonAsync("/api/duel/rooms/join", new { room.Code })).EnsureSuccessStatusCode();
        var players = (await host.GetFromJsonAsync<DuelRoomView>($"/api/duel/rooms/{room.Id}"))!.Players;
        var deck = Deck();
        string endpoint = $"/api/duel/rooms/{room.Id}/deck";
        // 旧协议没有外观数组，原画普通版仍可自由构筑。
        (await guest.PutAsJsonAsync(endpoint, new { deck.MainDeck, deck.ExtraDeck })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.PutAsJsonAsync(endpoint, deck)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hostId = players[0].UserId;
            var profile = db.PlayerProfiles.Single(p => p.UserId == hostId);
            profile.OwnedArtIds = [Alternate, AlternateHouse, Ash];
            profile.OwnedCards = [new OwnedCard(Ash, 1, 1)];
            await db.SaveChangesAsync();
        }
        // 同一材质共用库存，不能用不同画面重复消费。
        deck.MainAppearances[0] = new(Ash, 1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.PutAsJsonAsync(endpoint, deck)).StatusCode);
        deck.MainAppearances[0] = new(Ash, 0);
        (await host.PutAsJsonAsync(endpoint, deck)).EnsureSuccessStatusCode();
        var owner = players[0].UserId;
        var opponent = players[1].UserId;
        rooms.Connect(owner, room.Id);
        rooms.Connect(opponent, room.Id);
        var outdated = Assert.Throws<ApiException>(() => rooms.SetReady(owner, room.Id, true, "old-rules"));
        Assert.Equal(409, outdated.StatusCode);
        Assert.Equal("DUEL_RULE_PACKAGE_MISMATCH", outdated.Code);
        Assert.Equal("Waiting", rooms.SetReady(opponent, room.Id, true).Status);
        string rules = DuelRulePackage.CreateDefault(DuelCardCatalog.CreateDefault()).Fingerprint;
        Assert.Equal("Running", rooms.SetReady(owner, room.Id, true, rules).Status);
        var snapshot = rooms.Get(owner, room.Id).Duel!;
        // 洗牌后每张副本恰在手牌或牌库之一，牌库预览不能返回实例句柄。
        var hand = snapshot.Cards.Where(c => c.Owner == 0 && c.Zone == DuelZone.Hand);
        var remaining = rooms.Preview(owner, room.Id, 0, DuelZone.Deck).Cards;
        Assert.All(remaining, c => Assert.Empty(c.ViewCardId));
        Assert.Single(hand.Select(c => (c.ArtId, c.Rarity)).Concat(remaining.Select(c => (c.ArtId, c.Rarity)))
            .Where(pair => pair == (Alternate, 1)));
        Assert.Equal(AlternateHouse, rooms.Preview(owner, room.Id, 0, DuelZone.ExtraDeck).Cards.Single().ArtId);
        foreach (var zone in new[] { DuelZone.Deck, DuelZone.ExtraDeck })
            Assert.All(rooms.Preview(opponent, room.Id, 0, zone).Cards,
                c => { Assert.Empty(c.ArtId); Assert.Equal(0, c.Rarity); Assert.Empty(c.DefinitionId); });
        var resumed = await rooms.Connect(opponent, room.Id).Updates.ReadAsync();
        AssertHidden(JsonSerializer.Serialize(resumed));
        rooms.Submit(owner, room.Id, new DuelInputRequest(Guid.NewGuid(), new SeatInput
        {
            Revision = snapshot.Revision,
            ActionToken = snapshot.Actions.Single(a => a.Kind == DuelCommandKind.Surrender).ActionToken
        }));
        var replay = Assert.Single((await host.GetFromJsonAsync<DuelReplaySummary[]>("/api/duel/replays"))!);
        using var record = await host.GetFromJsonAsync<JsonDocument>($"/api/duel/replays/{replay.Id}");
        var tracks = record!.RootElement.GetProperty("tracks").EnumerateArray().ToDictionary(t => t.GetProperty("seat").GetInt32());
        Assert.Contains(Alternate, tracks[0].GetRawText());
        Assert.Contains(AlternateHouse, tracks[0].GetRawText());
        AssertHidden(tracks[1].GetRawText());
    }

    static void AssertHidden(string wire)
    {
        Assert.DoesNotContain("\"" + Alternate + "\"", wire);
        Assert.DoesNotContain("\"" + AlternateHouse + "\"", wire);
    }

    async Task<HttpClient> Register()
    {
        var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/register",
            new { username = "Art" + Guid.NewGuid().ToString("N")[..12], password = "correct-horse-42" });
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.RootElement.GetProperty("accessToken").GetString());
        return client;
    }
}
