// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     PluralKit beyond the message log's basics. <c>user1</c> plays
///     <c>pk</c>: PluralKit deletes their original and reposts it through a webhook, which is a bot author with no
///     member. Leveling, the spam filter, custom commands and thread locks never ask PluralKit; they skip the webhook
///     because it isn't a member. The message log points at <c>#modlog</c>, and PluralKit is configured unless a test
///     restarts the bot without it.
/// </summary>
[Collection(TestCollections.Serial)]
public sealed class PluralKitAcrossFeaturesTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly FakePluralKit _pluralKit = new();
    private readonly FakeUser _webhook = new(1_100_000_000_000_006_001, "Alice", true);
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;
    private FakeUser Pk => this._bot.Guild.User1;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private ModeratorId Owner => new(Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Func<RecordedRequest, bool> IsDeleteLog
        => request => this._bot.IsModLogPost(request)
                      && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                          .StartsWith("Message deleted", StringComparison.Ordinal) == true;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync(new Dictionary<string, string?> { ["pluralkitToken"] = "fake-token" });
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync(Dictionary<string, string?> configuration)
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
        {
            builder.Configuration.AddInMemoryCollection(configuration);
            builder.Services.AddHttpClient("Pluralkit").ConfigurePrimaryHttpMessageHandler(() => this._pluralKit);
        });
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        (await Settings.SetLogChannelSetting(GuildLogType.MessageDeleted, GuildId, Owner,
            new ChannelId(Guild.ModLog.Id))).ShouldBeSetOrUnchanged();
    }

    /// <summary>
    ///     With the token and user agent set but no API endpoint, PluralKit should count as not configured and
    ///     the delete be logged as usual.
    /// </summary>
    [Fact]
    public async Task WithoutAnApiEndpoint_AQuickDelete_IsStillLogged()
    {
        await StartAsync(new Dictionary<string, string?>
        {
            ["pluralkitToken"] = "fake-token", ["pluralkitApiEndpoint"] = ""
        });
        var messageId = await SendLoggedAsync(Pk, "plain");

        this._bot.DeleteMessage(messageId, Channel);

        (await this._bot.Rest.ReceivesRequestWithinAsync(IsDeleteLog, TimeSpan.FromSeconds(5))).ShouldBeTrue();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.MessageHistory.OfType<MessageDeletedEntry>().AnyAsync(Token)).ShouldBeTrue();
        this._bot.Logs.Errors.ShouldBeEmpty();
        this._bot.Logs.Events.ShouldContain(logEvent =>
            logEvent.RenderMessage(null).Contains("pluralkitApiEndpoint is missing", StringComparison.Ordinal));
        this._pluralKit.Lookups.ShouldBeEmpty();
    }

    /// <summary>A proxy deleted over a minute later is logged from the stored link, without asking PluralKit.</summary>
    [Fact]
    public async Task DeletingAnOldProxy_UsesTheStoredLink_WithoutALookup()
    {
        var original = await SendLoggedAsync(Pk, "a:hello");
        var proxy = await SendOldProxyAsync("hello", DateTimeOffset.UtcNow.AddMinutes(-2));
        this._pluralKit.AddProxy(original, proxy, Pk, Guild, "abcde", "fghij");
        this._bot.DeleteMessage(original, Channel);
        await GrimoireTestBot.EventuallyAsync(LinkCountAsync, count => count > 0);

        this._bot.DeleteMessage(proxy, Channel);

        var embed = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == $"Message deleted in #{Channel.Name}");
        Field(embed, "Original Author").ShouldBe(Pk.Mention);
        Field(embed, "System Id").ShouldBe("abcde");
        Field(embed, "Member Id").ShouldBe("fghij");
        this._pluralKit.Lookups.ShouldNotContain($"messages/{proxy}");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Five proxies in a second. Each original is linked, not logged as deleted: lookups past the rate
    ///     limit wait in its queue and are not refused.
    /// </summary>
    [Fact]
    public async Task FiveQuickProxies_AreAllLinked_AndNoneLoggedAsDeleted()
    {
        var pairs = new List<(ulong Original, ulong Proxy)>();
        for (var i = 0; i < 5; i++)
            pairs.Add(await ProxyAsync($"hello {i}"));

        foreach (var (original, _) in pairs)
            this._bot.DeleteMessage(original, Channel);

        (await GrimoireTestBot.EventuallyAsync(LinkCountAsync, count => count >= pairs.Count)).ShouldBe(pairs.Count);
        (await this._bot.SentAfterSettlingAsync(IsDeleteLog)).ShouldBeFalse();
    }

    /// <summary>In a channel the message log never logs, neither message is saved and PluralKit isn't asked.</summary>
    [Fact]
    public async Task InANeverLoggedChannel_NothingIsSaved_AndPluralKitIsNotAsked()
    {
        (await Settings.SetChannelLogOverride(new ChannelId(Channel.Id), GuildId, Owner,
            MessageLogOverrideOption.NeverLog, Token)).ShouldBeSetOrUnchanged();
        var original = this._bot.SendMessage(Pk, Channel, "a:hello");
        var proxy = this._bot.SendMessage(this._webhook, Channel, "hello");
        this._pluralKit.AddProxy(original, proxy, Pk, Guild, "abcde", "fghij");

        this._bot.DeleteMessage(original, Channel);

        (await this._bot.SentAfterSettlingAsync(IsDeleteLog)).ShouldBeFalse();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Messages.AnyAsync(Token)).ShouldBeFalse();
        this._pluralKit.Lookups.ShouldBeEmpty();
    }

    /// <summary>
    ///     The original earns <c>pk</c> XP once, the proxy earns nothing for the webhook, and
    ///     a second proxied message inside the timeout earns nothing, because the timeout is per account.
    /// </summary>
    [Fact]
    public async Task ProxiedMessages_EarnXpOnlyForTheMember_OncePerTimeout()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);

        await ProxyAsync("hello");
        (await WaitForXpAsync(Pk, 1)).Count.ShouldBe(1);
        await ProxyAsync("hello again");

        (await this._bot.AfterSettlingAsync(() => XpAsync(Pk))).Count.ShouldBe(1);
        (await XpAsync(this._webhook)).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Levelling up through proxied messages rewards <c>pk</c>, and the log names them.</summary>
    [Fact]
    public async Task LevellingUpThroughProxies_RewardsTheMember()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        (await Settings.SetLogChannelSetting(GuildLogType.Leveling, GuildId, Owner,
            new ChannelId(Guild.LevelLog.Id), Token)).ShouldBeSetOrUnchanged();
        (await Settings.SetLogChannelSetting(GuildLogType.LevelRewards, GuildId, Owner,
            new ChannelId(Guild.LevelLog.Id), Token)).ShouldBeSetOrUnchanged();
        (await Settings.SetLevelingSettings(GuildId, Owner, LevelSettings.Amount, 15, Token)).ShouldBeSaved();
        (await Settings.SetRewardAsync(GuildId, Owner, new RewardEntry(new RoleId(Guild.KickerRoleId), Level.FromDatabase(2), null), Token))
            .ShouldSucceed();

        await ProxyAsync("level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       == $"{Pk.Mention} has earned <@&{Guild.KickerRoleId}>");
        Guild.GetMember(Pk).RoleIds.ShouldContain(Guild.KickerRoleId);
        (await this._bot.AfterSettlingAsync(() => XpAsync(this._webhook))).ShouldBeEmpty();
    }

    /// <summary>
    ///     Spamming through proxies mutes <c>pk</c> once from the originals. The filter's delete of an
    ///     original fails quietly because PluralKit got there first, and the proxies stay, because webhooks are skipped.
    /// </summary>
    [Fact]
    public async Task SpamThroughProxies_MutesTheMember_AndLeavesTheProxies()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await Settings.SetMuteRole(GuildId, Owner, new RoleId(muteRoleId), Token)).ShouldBeSaved();
        var proxies = new List<ulong>();
        this._bot.Rest.On(HttpMethod.Delete, @"channels/\d+/messages/\d+",
            _ => FakeDiscordRest.Error(HttpStatusCode.NotFound, 10008, "Unknown Message"));

        for (var i = 0; i < 6; i++)
        {
            var original = this._bot.SendMessage(Pk, Channel, "a:buy cheap gold now");
            var proxy = this._bot.SendMessage(this._webhook, Channel, "buy cheap gold now");
            this._pluralKit.AddProxy(original, proxy, Pk, Guild, "abcde", "fghij");
            proxies.Add(proxy);
            await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
        }

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path.EndsWith(
                                                                $"/members/{Pk.Id}/roles/{muteRoleId}",
                                                                StringComparison.Ordinal));
        await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Mute");
        await this._bot.SettleAsync();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.ToListAsync(Token)).ShouldHaveSingleItem().UserId.ShouldBe(new UserId(Pk.Id));
        this._bot.Rest.Requests.Where(request => request.Method == HttpMethod.Delete)
            .Select(request => request.Path)
            .ShouldNotContain(path => proxies.Any(proxy => path == $"channels/{Channel.Id}/messages/{proxy}"));
    }

    /// <summary>
    ///     An original that starts with the trigger, as with an auto-proxy, runs the command once. With
    ///     a prefix tag the original doesn't start with it. The proxy never runs it, because the webhook is a bot.
    /// </summary>
    [Theory]
    [InlineData("!hello", 1)]
    [InlineData("a:!hello", 0)]
    public async Task AProxiedTrigger_RunsOnlyFromTheOriginal(string original, int expectedPosts)
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.RunSlashCommandAndWaitAsync("commands", Guild.Admin, SlashOption.Subcommand("learn",
            SlashOption.String("name", "hello"), SlashOption.String("content", "Hello there!")));

        this._bot.SendMessage(Pk, Channel, original);
        this._bot.SendMessage(this._webhook, Channel, "!hello");

        if (expectedPosts > 0)
            await this._bot.Rest.WaitForRequestAsync(IsPostInChannel);
        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(IsPostInChannel).ShouldBe(expectedPosts);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.CustomCommandUsages.ToListAsync(Token)).Select(use => use.UserId.Value)
            .ShouldBe(Enumerable.Repeat(Pk.Id, expectedPosts));
    }

    /// <summary>In a locked thread, the lock deletes <c>pk</c>'s original.</summary>
    [Fact]
    public async Task InALockedThread_TheOriginalIsDeleted()
    {
        var thread = Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var original = this._bot.SendMessage(Pk, thread, "a:can I still post?");
        this._bot.SendMessage(this._webhook, thread, "can I still post?");

        (await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                             && request.Path ==
                                                             $"channels/{thread.Id}/messages/{original}"))
            .AuditLogReason.ShouldBe("Thread is locked.");
    }

    /// <summary>
    ///     The proxy is deleted as well: every webhook message in a locked thread is.
    /// </summary>
    [Fact]
    public async Task InALockedThread_TheProxyIsDeletedToo()
    {
        var thread = Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        this._bot.SendMessage(Pk, thread, "a:can I still post?");
        var proxy = this._bot.SendMessage(this._webhook, thread, "can I still post?");

        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Delete
                                                           && request.Path == $"channels/{thread.Id}/messages/{proxy}"))
            .ShouldBeTrue();
    }

    /// <summary><c>/Purge User</c> on <c>pk</c> leaves the proxies, whose author is the webhook.</summary>
    [Fact]
    public async Task PurgeUser_OnTheMember_LeavesTheProxies()
    {
        var ids = this._bot.Rest.SeedHistory(Channel, [
            .. Enumerable.Range(0, 6)
                .Select(i => (i % 2 == 0 ? Pk : this._webhook, DateTimeOffset.UtcNow.AddMinutes(-60 + i)))
        ]);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("purge", Guild.Moderator,
            SlashOption.Subcommand("user", SlashOption.User("user", Pk), SlashOption.Integer("count", 10)));

        reply.Description.ShouldBe("Purged 3 messages");
        this._bot.Rest.HistoryIds(Channel).ShouldBe([ids[1], ids[3], ids[5]]);
    }

    /// <summary>The original, then the proxy PluralKit posts in its place, both saved by the message log.</summary>
    private async Task<(ulong Original, ulong Proxy)> ProxyAsync(string content)
    {
        var original = await SendLoggedAsync(Pk, $"a:{content}");
        var proxy = await SendLoggedAsync(this._webhook, content);
        this._pluralKit.AddProxy(original, proxy, Pk, Guild, "abcde", "fghij");
        return (original, proxy);
    }

    private async Task<ulong> SendLoggedAsync(FakeUser author, string content)
        => await WaitUntilSavedAsync(this._bot.SendMessage(author, Channel, content));

    /// <summary>A proxy posted at <paramref name="at" />, so its snowflake dates it then, saved by the message log.</summary>
    private async Task<ulong> SendOldProxyAsync(string content, DateTimeOffset at)
    {
        const long discordEpochMilliseconds = 1_420_070_400_000;
        var messageId = (ulong)(at.ToUnixTimeMilliseconds() - discordEpochMilliseconds) << 22;
        this._bot.Gateway.Dispatch("MESSAGE_CREATE",
            new JsonObject
            {
                ["id"] = messageId.ToString(),
                ["channel_id"] = Channel.Id.ToString(),
                ["guild_id"] = Guild.Id.ToString(),
                ["author"] = this._webhook.ToJson(),
                ["webhook_id"] = this._webhook.Id.ToString(),
                ["content"] = content,
                ["timestamp"] = at.ToString("O"),
                ["edited_timestamp"] = null,
                ["tts"] = false,
                ["mention_everyone"] = false,
                ["mentions"] = new JsonArray(),
                ["mention_roles"] = new JsonArray(),
                ["attachments"] = new JsonArray(),
                ["embeds"] = new JsonArray(),
                ["components"] = new JsonArray(),
                ["pinned"] = false,
                ["type"] = 0,
                ["flags"] = 0
            });
        return await WaitUntilSavedAsync(messageId);
    }

    private async Task<ulong> WaitUntilSavedAsync(ulong messageId)
    {
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId), Token);
        }, saved => saved)).ShouldBeTrue();
        return messageId;
    }

    private async Task<int> LinkCountAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.ProxiedMessages.CountAsync(Token);
    }

    private Task<List<EarnedXp>> WaitForXpAsync(FakeUser user, int count)
        => GrimoireTestBot.EventuallyAsync(() => XpAsync(user), earned => earned.Count >= count);

    private async Task<List<EarnedXp>> XpAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>()
            .Where(xp => xp.UserId == new UserId(user.Id))
            .ToListAsync(Token);
    }

    private bool IsPostInChannel(RecordedRequest request)
        => request.Method == HttpMethod.Post && request.Path == $"channels/{Channel.Id}/messages";

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
