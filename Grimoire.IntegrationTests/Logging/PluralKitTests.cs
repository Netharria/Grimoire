// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     PluralKit proxies in the message log. PluralKit deletes a member's message and reposts it
///     through a webhook. The bot asks PluralKit about deleted messages under a minute old. When the deleted one was
///     an original, it links it to the proxy instead of logging a delete. A later delete of the proxy is logged with
///     the original author and the system and member ids. Leveling and the spam filter don't use PluralKit.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class PluralKitTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly FakePluralKit _pluralKit = new();
    private readonly FakeUser _webhook = new(1_100_000_000_000_006_001, "Alice", true);
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;

    private Func<RecordedRequest, bool> IsDeleteLog
        => request => this._bot.IsModLogPost(request)
                      && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                          .StartsWith("Message deleted", StringComparison.Ordinal) == true;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
        {
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["pluralkitToken"] = "fake-token" });
            builder.Services.AddHttpClient("Pluralkit").ConfigurePrimaryHttpMessageHandler(() => this._pluralKit);
        });
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.MessageDeleted,
                new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id)))
            .ShouldBeSetOrUnchanged();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>When PluralKit deletes the original it proxied, that's linked, not logged as a delete.</summary>
    [Fact]
    public async Task TheOriginalBeingReplacedByAProxy_IsLinked_NotLogged()
    {
        var (original, proxy) = await ProxyAsync("hello");

        this._bot.DeleteMessage(original, Channel);

        (await GrimoireTestBot.EventuallyAsync(LinksAsync, links => links.Count > 0)).ShouldHaveSingleItem()
            .ShouldBe((proxy, original, "abcde", "fghij"));
        (await this._bot.SentAfterSettlingAsync(IsDeleteLog)).ShouldBeFalse();
        this._pluralKit.Lookups.ShouldContain($"messages/{original}");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     PluralKit confirms the proxy but sends no system or member, as when the member was deleted. The original's
    ///     delete is PluralKit's: it isn't logged, and no link is saved.
    /// </summary>
    [Fact]
    public async Task AProxyOfADeletedMember_IsNotLoggedOrLinked()
    {
        var original = await SendLoggedAsync(Guild.User1, "a:hello");
        var proxy = await SendLoggedAsync(this._webhook, "hello");
        this._pluralKit.AddProxyOfDeletedMember(original, proxy, Guild.User1, Guild);

        this._bot.DeleteMessage(original, Channel);

        (await this._bot.SentAfterSettlingAsync(IsDeleteLog)).ShouldBeFalse();
        this._pluralKit.Lookups.ShouldContain($"messages/{original}");
        (await LinksAsync()).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Deleting the proxy afterwards is logged against the member who wrote it.</summary>
    [Fact]
    public async Task DeletingTheProxy_IsLoggedWithTheOriginalAuthorAndSystem()
    {
        var (original, proxy) = await ProxyAsync("hello");
        this._bot.DeleteMessage(original, Channel);
        await GrimoireTestBot.EventuallyAsync(LinksAsync, links => links.Count > 0);

        this._bot.DeleteMessage(proxy, Channel);

        var embed = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == $"Message deleted in #{Channel.Name}");
        Field(embed, "Original Author").ShouldBe(Guild.User1.Mention);
        Field(embed, "System Id").ShouldBe("abcde");
        Field(embed, "Member Id").ShouldBe("fghij");
        Field(embed, "**Content**").ShouldBe("hello");
    }

    /// <summary>A message PluralKit doesn't know is deleted and logged as usual.</summary>
    [Fact]
    public async Task AMessagePluralKitDoesNotKnow_IsLoggedAsUsual()
    {
        var messageId = await SendLoggedAsync(Guild.User1, "plain");

        this._bot.DeleteMessage(messageId, Channel);

        Field(
            await this._bot.WaitForModLogEmbedAsync(e =>
                e["author"]?["name"]?.GetValue<string>() == $"Message deleted in #{Channel.Name}"),
            "Author").ShouldBe(Guild.User1.Mention);
        (await LinksAsync()).ShouldBeEmpty();
    }

    /// <summary>Editing a proxy shows the stored avatar of the member behind it, as the delete log does, not the webhook.</summary>
    [Fact]
    public async Task EditingAProxy_ShowsTheOriginalAuthorsAvatar()
    {
        const string hash = "abcdef0123456789abcdef0123456789";
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.MessageEdited,
            new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id),
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        var (original, proxy) = await ProxyAsync("hello");
        this._bot.DeleteMessage(original, Channel);
        await GrimoireTestBot.EventuallyAsync(LinksAsync, links => links.Count > 0);
        await this._bot.SetModuleAsync(Module.UserLog, true);
        this._bot.UpdateProfile(Guild.User1, avatarHash: hash);
        await this._bot.SettleAsync();

        this._bot.EditMessage(proxy, this._webhook, Channel, "hello again");

        var embed = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == $"Message edited in #{Channel.Name}");
        embed["thumbnail"]!["url"]!.GetValue<string>().ShouldContain(hash);
    }

    /// <summary>A delete of a message that was never logged asks PluralKit nothing.</summary>
    [Fact]
    public async Task DeletingAnUnloggedMessage_AsksPluralKitNothing()
    {
        this._bot.DeleteMessage(this._bot.NextSnowflake(), Channel);

        await this._bot.SettleAsync();
        this._pluralKit.Lookups.ShouldBeEmpty();
    }

    /// <summary>
    ///     A PluralKit failure doesn't cost the delete log: a refused token, a reply that isn't JSON, and one whose
    ///     shape changed each still log the delete.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.OK, "<html>Service unavailable</html>")]
    [InlineData(HttpStatusCode.OK, """{"id": 12345, "original": ["not", "a", "string"]}""")]
    public async Task APluralKitFailure_StillLogsTheDelete(HttpStatusCode status, string body)
    {
        var messageId = await SendLoggedAsync(Guild.User1, "plain");
        this._pluralKit.FailWith(status, body);

        this._bot.DeleteMessage(messageId, Channel);

        Field(
            await this._bot.WaitForModLogEmbedAsync(e =>
                e["author"]?["name"]?.GetValue<string>() == $"Message deleted in #{Channel.Name}"),
            "Author").ShouldBe(Guild.User1.Mention);
    }

    /// <summary>A burst of deletes waits its turn in the rate limiter's queue, and every one is logged.</summary>
    [Fact]
    public async Task ABurstOfDeletes_IsAllLogged()
    {
        ulong[] messageIds =
            [.. await Task.WhenAll(Enumerable.Range(0, 5).Select(i => SendLoggedAsync(Guild.User1, $"plain {i}")))];

        foreach (var messageId in messageIds)
            this._bot.DeleteMessage(messageId, Channel);

        var logged = await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(
                this._bot.Rest.Requests.Count(request =>
                    this._bot.IsModLogPost(request) && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                        .StartsWith("Message deleted", StringComparison.Ordinal) == true)),
            count => count >= messageIds.Length);
        logged.ShouldBe(messageIds.Length);
    }

    /// <summary>Without PluralKit configured, the bot says so once, not on every delete.</summary>
    [Fact]
    public async Task WithoutPluralKitConfigured_TheWarningIsLoggedOnce()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.MessageDeleted,
            new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id),
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        foreach (var content in new[] { "first", "second", "third" })
        {
            this._bot.DeleteMessage(await SendLoggedAsync(Guild.User1, content), Channel);
            await this._bot.WaitForModLogEmbedAsync(e => e["fields"]?.AsArray()
                .Any(field => field?["value"]?.GetValue<string>() == content) == true);
        }

        this._bot.Logs.Events.Count(logEvent =>
                logEvent.MessageTemplate.Text.Contains("PluralKit integration is off", StringComparison.Ordinal))
            .ShouldBe(1);
    }

    /// <summary>The original, then the proxy PluralKit posts in its place, both saved by the message log.</summary>
    private async Task<(ulong Original, ulong Proxy)> ProxyAsync(string content)
    {
        var original = await SendLoggedAsync(Guild.User1, $"a:{content}");
        var proxy = await SendLoggedAsync(this._webhook, content);
        this._pluralKit.AddProxy(original, proxy, Guild.User1, Guild, "abcde", "fghij");
        return (original, proxy);
    }

    private async Task<ulong> SendLoggedAsync(FakeUser author, string content)
    {
        var messageId = this._bot.SendMessage(author, Channel, content);
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
        }, saved => saved)).ShouldBeTrue();
        return messageId;
    }

    private async Task<List<(ulong, ulong, string, string)>> LinksAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return
        [
            .. (await dbContext.ProxiedMessages.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
            .Select(link => (link.ProxyMessageId.Value, link.OriginalMessageId.Value, link.SystemId.Value,
                link.MemberId.Value))
        ];
    }

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
