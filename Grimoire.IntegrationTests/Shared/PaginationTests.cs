// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Paged replies. <c>ReplyPagedAsync</c> backs <c>/Mutes View</c> and <c>/Log Message ViewOverrides</c>: DSharpPlus
///     Interactivity edits the deferred response to page 1 with five buttons (<c>leftskip</c>, <c>left</c>,
///     <c>stop</c>, <c>right</c>, <c>rightskip</c>), and answers each click on them with a deferred update (callback
///     type 6) and an edit of the message. Clicks from anyone but the invoker are acknowledged and do nothing.
///     <c>/Commands History</c>, <c>/SinLog</c>, <c>/SpamFilter View</c>, <c>/Rewards View</c> and <c>/Ignore View</c>
///     page without buttons, as an edit followed by follow-ups. Neither leaderboard is paged: both show 15 rows.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class PaginationTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const int DeferredUpdateCallback = 6;
    private const ulong FirstExtraChannelId = 1_100_000_000_000_050_000;
    private static readonly string[] _paginationButtons = ["leftskip", "left", "stop", "right", "rightskip"];

    /// <summary>How long a stranger's click on an open paginator is given to turn the page.</summary>
    private static readonly TimeSpan _openPaginatorWindow = TimeSpan.FromSeconds(2);

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The invoker moves forward, back and to either end, and every item is on some page.</summary>
    [Fact]
    public async Task TheInvokerPagesForwardBackAndToEitherEnd()
    {
        var muted = await SeedMutesAsync(400);

        var (command, first) = await RunPagedAsync(Guild.Admin, "mutes", SlashOption.Subcommand("view"));

        var pages = int.Parse(Footer(first).Split(' ').Last());
        pages.ShouldBeGreaterThanOrEqualTo(3);
        Footer(first).ShouldBe($"Page 1 of {pages}");
        GrimoireTestBot.ComponentIds(first).ShouldBe(_paginationButtons);
        Footer(await ClickAsync(command, Guild.Admin, "right")).ShouldBe($"Page 2 of {pages}");
        Footer(await ClickAsync(command, Guild.Admin, "rightskip")).ShouldBe($"Page {pages} of {pages}");
        Footer(await ClickAsync(command, Guild.Admin, "left")).ShouldBe($"Page {pages - 1} of {pages}");
        var backToFirst = await ClickAsync(command, Guild.Admin, "leftskip");
        Footer(backToFirst).ShouldBe($"Page 1 of {pages}");
        Description(backToFirst).ShouldBe(Description(first));

        var everyPage = await ReadEveryPageAsync(command, Guild.Admin);
        foreach (var userId in muted)
            everyPage.ShouldContain($"`{userId}` (left the server)");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Another member's click is acknowledged and changes nothing; the invoker's still works.</summary>
    [Fact]
    public async Task Buttons_WorkForTheInvokerOnly()
    {
        await SeedMutesAsync(200);
        var (command, first) = await RunPagedAsync(Guild.Admin, "mutes", SlashOption.Subcommand("view"));

        List<FakeInteraction> clicks = [];
        foreach (var stranger in new[] { Guild.User1, Guild.Moderator, Guild.Owner })
        {
            var click = this._bot.ClickButton(stranger, first, "right");
            (await this._bot.Rest.WaitForRequestAsync(click.IsCallback)).Json!["type"]!.GetValue<int>()
                .ShouldBe(DeferredUpdateCallback);
            clicks.Add(click);
        }

        (await this._bot.Rest.ReceivesRequestWithinAsync(
                request => clicks.Any(click => click.IsOriginalResponseEdit(request)), _openPaginatorWindow))
            .ShouldBeFalse("a stranger's click should not turn the page");

        Footer(this._bot.ResponseMessageOf(command)!).ShouldStartWith("Page 1 of ");
        Footer(await ClickAsync(command, Guild.Admin, "right")).ShouldStartWith("Page 2 of ");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Stop leaves the page that was showing, with its buttons disabled, and later clicks do nothing.</summary>
    [Fact]
    public async Task Stop_KeepsThePage_AndDisablesTheButtons()
    {
        await SeedMutesAsync(200);
        var (command, _) = await RunPagedAsync(Guild.Admin, "mutes", SlashOption.Subcommand("view"));
        await ClickAsync(command, Guild.Admin, "right");

        this._bot.ClickButton(Guild.Admin, this._bot.ResponseMessageOf(command).ShouldNotBeNull(), "stop");
        var stopped = await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this._bot.ResponseMessageOf(command).ShouldNotBeNull()),
            message => Buttons(message).All(button => button["disabled"]?.GetValue<bool>() == true));

        Footer(stopped).ShouldStartWith("Page 2 of ");
        Buttons(stopped).ShouldAllBe(button => button["disabled"]!.GetValue<bool>());
        var late = this._bot.ClickButton(Guild.Admin, stopped, "left");
        (await this._bot.SentAfterSettlingAsync(late.IsOriginalResponseEdit)).ShouldBeFalse();
        Footer(this._bot.ResponseMessageOf(command)!).ShouldStartWith("Page 2 of ");
    }

    /// <summary>A list that fits one embed is a plain reply, with no footer and no buttons.</summary>
    [Fact]
    public async Task AShortList_HasNoButtons()
    {
        await OverrideChannelsAsync(3);

        var (_, reply) = await RunPagedAsync(Guild.Admin, "log",
            SlashOption.Group("message", SlashOption.Subcommand("view_channels")));

        GrimoireTestBot.ComponentIds(reply).ShouldBeEmpty();
        reply["embeds"]![0]!["footer"].ShouldBeNull();
    }

    /// <summary>Rules on 150 channels are paged, and every channel is on some page.</summary>
    [Fact]
    public async Task SpamFilterView_With150Rules_IsPaged()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var channels = AnswerForExtraChannels(150);
        foreach (var channel in channels)
            (await Settings.SetSpamFilterOverrideAsync(new ChannelId(channel), GuildId,
                new ModeratorId(Guild.Admin.Id), SpamFilterOverrideOption.NeverFilter, Token)).ShouldBeSaved();

        var pages = await FollowUpPagesAsync("spam_filter", SlashOption.Subcommand("view"));

        pages[0]["author"]!["name"]!.GetValue<string>().ShouldBe("Spam filter channel rules");
        pages.Count.ShouldBeGreaterThan(1);
        var everyPage = string.Join("\n", pages.Select(page => page["description"]!.GetValue<string>()));
        foreach (var channel in channels)
            everyPage.ShouldContain($"<#{channel}> · ✖ Never filter *(a thread, or a deleted channel)*");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The ephemeral mute list pages too, and every page keeps the Mute Role field.</summary>
    [Fact]
    public async Task MutesView_EphemeralList_PagesForTheInvoker()
    {
        var muted = await SeedMutesAsync(200);

        var (command, first) = await RunPagedAsync(Guild.Admin, "mutes", SlashOption.Subcommand("view"));

        ((first["flags"]!.GetValue<int>() & (1 << 6)) != 0).ShouldBeTrue("the list is ephemeral");
        var pages = await ReadPagesAsync(command, Guild.Admin);
        pages.Count.ShouldBeGreaterThan(1);
        pages.ShouldAllBe(page => page["embeds"]![0]!["fields"]![0]!["name"]!.GetValue<string>() == "Mute Role");
        var everyPage = string.Join("\n", pages.Select(Description));
        foreach (var userId in muted)
            everyPage.ShouldContain($"`{userId}` (left the server)");
    }

    /// <summary>A long list of channel rules is sent as several embeds, every channel listed.</summary>
    [Fact]
    public async Task LogMessageViewChannels_LongList_IsPaged()
    {
        var channels = await OverrideChannelsAsync(150);

        var pages = await FollowUpPagesAsync("log",
            SlashOption.Group("message", SlashOption.Subcommand("view_channels")));

        pages[0]["author"]!["name"]!.GetValue<string>().ShouldBe("Message log channel rules");
        pages.Count.ShouldBeGreaterThan(1);
        var everyPage = string.Join("\n", pages.Select(page => page["description"]!.GetValue<string>()));
        foreach (var channel in channels)
            everyPage.ShouldContain($"<#{channel}> · ✖ Never log *(a thread, or a deleted channel)*");
    }

    /// <summary>
    ///     Runs a ported view and returns the first embed of each message it sent: the reply, then its follow-ups.
    /// </summary>
    private async Task<IReadOnlyList<JsonNode>> FollowUpPagesAsync(string command, params SlashOption[] options)
    {
        var interaction = this._bot.RunSlashCommand(command, Guild.Admin, options);
        await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup);
        await this._bot.SettleAsync();
        return
        [
            .. this._bot.Rest.Requests
                .Where(request => request.Path.Contains(interaction.Token, StringComparison.Ordinal)
                                  && request.Json?["embeds"]?[0] is not null)
                .Select(request => request.Json!["embeds"]![0]!)
        ];
    }

    /// <summary>Gives <paramref name="count" /> members who left the server a mute in force, and returns their ids.</summary>
    private async Task<IReadOnlyList<ulong>> SeedMutesAsync(int count)
    {
        var muted = Enumerable.Range(0, count).Select(i => 1_100_000_000_000_010_000 + (ulong)i).ToArray();
        await using var settingsContext = database.CreateSettingsDbContext();
        var now = DateTimeOffset.UtcNow;
        foreach (var userId in muted)
            settingsContext.Mutes.Add(SettingsRows.Mute(new UserId(userId), GuildId,
                new ModeratorId(Guild.Moderator.Id),
                new SinId((long)(userId % 1_000_000)), now.AddMinutes(-10), now.AddMinutes(10)));
        await settingsContext.SaveChangesAsync(Token);
        return muted;
    }

    private async Task<(FakeInteraction Command, JsonObject Message)> RunPagedAsync(FakeUser invoker, string command,
        params SlashOption[] options)
    {
        var interaction = this._bot.RunSlashCommand(command, invoker, options);
        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit);
        var message = this._bot.ResponseMessageOf(interaction).ShouldNotBeNull();
        if (GrimoireTestBot.ComponentIds(message).Contains("right"))
            await UntilThePaginatorListensAsync(message, invoker);
        return (interaction, message);
    }

    /// <summary>
    ///     Waits until the paginator on <paramref name="message" /> acknowledges a stranger's click, which turns no page.
    /// </summary>
    private async Task UntilThePaginatorListensAsync(JsonObject message, FakeUser invoker)
    {
        var stranger = invoker == Guild.User1 ? Guild.Higher : Guild.User1;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var probe = this._bot.ClickButton(stranger, message, "right");
            if (await this._bot.Rest.ReceivesRequestWithinAsync(probe.IsCallback, TimeSpan.FromMilliseconds(200)))
                return;
        }

        throw new TimeoutException("The paginator never answered a click.");
    }

    /// <summary>Clicks a button on the command's reply, waits for the page to change, and returns the message.</summary>
    private async Task<JsonObject> ClickAsync(FakeInteraction command, FakeUser user, string button)
    {
        var click = this._bot.ClickButton(user, this._bot.ResponseMessageOf(command).ShouldNotBeNull(), button);
        await this._bot.Rest.WaitForRequestAsync(click.IsOriginalResponseEdit);
        return this._bot.ResponseMessageOf(command).ShouldNotBeNull();
    }

    /// <summary>Goes to the first page, then clicks forward through the last, returning each page as it was shown.</summary>
    private async Task<IReadOnlyList<JsonObject>> ReadPagesAsync(FakeInteraction command, FakeUser invoker)
    {
        var page = this._bot.ResponseMessageOf(command).ShouldNotBeNull();
        if (!Footer(page).StartsWith("Page 1 ", StringComparison.Ordinal))
            page = await ClickAsync(command, invoker, "leftskip");
        var count = int.Parse(Footer(page).Split(' ')[^1]);
        List<JsonObject> pages = [page];
        for (var i = 2; i <= count; i++)
        {
            page = await ClickAsync(command, invoker, "right");
            Footer(page).ShouldBe($"Page {i} of {count}");
            pages.Add(page);
        }

        return pages;
    }

    private async Task<string> ReadEveryPageAsync(FakeInteraction command, FakeUser invoker)
        => string.Join("\n", (await ReadPagesAsync(command, invoker)).Select(Description));

    /// <summary>Turns the message log on and gives <paramref name="count" /> extra channels a Never log rule.</summary>
    private async Task<IReadOnlyList<ulong>> OverrideChannelsAsync(int count)
    {
        await this._bot.ConfigureMessageLogAsync();
        var channels = AnswerForExtraChannels(count);
        foreach (var channel in channels)
            (await Settings.SetChannelLogOverride(new ChannelId(channel), GuildId,
                new ModeratorId(Guild.Admin.Id), MessageLogOverrideOption.NeverLog, Token)).ShouldBeSaved();
        return channels;
    }

    /// <summary>
    ///     Makes <c>GET channels/{id}</c> answer for <paramref name="count" /> text channels the fake guild doesn't
    ///     list, so a View can show far more overrides than the fixed guild has channels.
    /// </summary>
    private IReadOnlyList<ulong> AnswerForExtraChannels(int count)
    {
        var ids = Enumerable.Range(0, count).Select(i => FirstExtraChannelId + (ulong)i).ToArray();
        var known = Guild.Channels.Concat(Guild.Threads).ToDictionary(channel => channel.Id);
        this._bot.Rest.On(HttpMethod.Get, @"^channels/\d+$", request =>
        {
            var id = ulong.Parse(request.Path.Split('/')[1]);
            var channel = known.GetValueOrDefault(id) ??
                          (ids.Contains(id) ? new FakeChannel(id, $"extra-{id - FirstExtraChannelId}") : null);
            return channel is null
                ? FakeDiscordRest.Error(HttpStatusCode.NotFound, 10003, "Unknown Channel")
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Guild.ChannelJson(channel).ToJsonString(), Encoding.UTF8,
                        "application/json")
                };
        });
        return ids;
    }

    private static string Footer(JsonNode message) => message["embeds"]![0]!["footer"]!["text"]!.GetValue<string>();

    private static string Description(JsonNode message) => message["embeds"]![0]!["description"]!.GetValue<string>();

    private static IEnumerable<JsonNode> Buttons(JsonNode message)
        => message["components"]!.AsArray().SelectMany(row => row!["components"]!.AsArray()).Select(button => button!);
}
