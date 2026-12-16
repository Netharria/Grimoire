// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     PluralKit proxies in the bulk delete log. The single delete and edit logs name the member behind a proxy, and
///     so does the bulk delete dump.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class PluralKitBulkDeleteTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly FakePluralKit _pluralKit = new();
    private readonly FakeUser _webhook = new(1_100_000_000_000_006_101, "Alice", true);
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;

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
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(
                GuildLogType.BulkMessageDeleted,
                new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id)))
            .ShouldBeSetOrUnchanged();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Purged proxies are listed under the member who wrote them, not the webhook.</summary>
    [Fact]
    public async Task BulkDeletingProxies_NamesTheMemberBehindThem()
    {
        var proxies = new List<ulong>();
        foreach (var content in new[] { "one", "two", "three" })
            proxies.Add(await ProxyAsync(content));

        this._bot.BulkDeleteMessages(Channel, [.. proxies]);

        var post = await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                                       && request.Json?["embeds"]?[0]?["title"]
                                                                           ?.GetValue<string>() ==
                                                                       "Bulk message delete");
        post.Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldStartWith("**Messages deleted:** 3 · **Saved in the log:** 3\n");
        var dump = post.Files.ShouldHaveSingleItem().Value;
        foreach (var proxy in proxies)
            dump.ShouldContain(
                $"**user1** (`{Guild.User1.Id}`) via PluralKit (system `abcde`, member `fghij`) · message `{proxy}`\n");
        dump.ShouldNotContain(this._webhook.Id.ToString());
    }

    /// <summary>The original, replaced by a proxy and linked to it, as when PluralKit deletes the original. Returns the proxy.</summary>
    private async Task<ulong> ProxyAsync(string content)
    {
        var original = await SendLoggedAsync(Guild.User1, $"a:{content}");
        var proxy = await SendLoggedAsync(this._webhook, content);
        this._pluralKit.AddProxy(original, proxy, Guild.User1, Guild, "abcde", "fghij");
        this._bot.DeleteMessage(original, Channel);
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.ProxiedMessages.AnyAsync(link => link.ProxyMessageId == new MessageId(proxy));
        }, linked => linked)).ShouldBeTrue("the proxy should be linked to its original");
        await this._bot.SettleAsync();
        return proxy;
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
}
