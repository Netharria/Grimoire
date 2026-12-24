// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Moderation;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Paged replies: an edit of the deferred response with the first page, then a follow-up per page, with no buttons.
///     Neither leaderboard is paged: both show 15 rows.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class PaginationTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const ulong FirstExtraChannelId = 1_100_000_000_000_050_000;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>A list that fits one embed is a plain reply, with no footer and no buttons.</summary>
    [Fact]
    public async Task AShortList_HasNoButtons()
    {
        await this.OverrideChannelsAsync(3);

        var (_, reply) = await this.RunPagedAsync(
            this.Guild.Admin,
            "log",
            SlashOption.Group("message", SlashOption.Subcommand("view_channels"))
        );

        GrimoireTestBot.ComponentIds(reply).ShouldBeEmpty();
        reply["embeds"]![0]!["footer"].ShouldBeNull();
    }

    /// <summary>Rules on 150 channels are paged, and every channel is on some page.</summary>
    [Fact]
    public async Task SpamFilterView_With150Rules_IsPaged()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var channels = this.AnswerForExtraChannels(150);
        foreach (var channel in channels)
            await this._bot.UpdateSettingAsync<SpamFilterOverrides>(overrides =>
                overrides.With(new ChannelId(channel), ChannelRule.Never)
            );

        var pages = await this.FollowUpPagesAsync("spam_filter", SlashOption.Subcommand("view"));

        pages[0]["author"]!["name"]!.GetValue<string>().ShouldBe("Spam filter channel rules");
        pages.Count.ShouldBeGreaterThan(1);
        var everyPage = string.Join(
            "\n",
            pages.Select(page => page["description"]!.GetValue<string>())
        );
        foreach (var channel in channels)
            everyPage.ShouldContain(
                $"<#{channel}> · ✖ Never filter *(a thread, or a deleted channel)*"
            );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The private mute list pages as follow-ups too, with every member on some page.</summary>
    [Fact]
    public async Task MutesView_LongList_IsPaged()
    {
        var muted = await this.SeedMutesAsync(200);

        var pages = await this.FollowUpPagesAsync("mutes", SlashOption.Subcommand("view"));

        pages[0]["author"]!["name"]!.GetValue<string>().ShouldBe("Mutes");
        pages.Count.ShouldBeGreaterThan(1);
        var everyPage = string.Join(
            "\n",
            pages.Select(page => page["description"]!.GetValue<string>())
        );
        foreach (var userId in muted)
            everyPage.ShouldContain($"<@{userId}> · ends ");
        everyPage.ShouldContain("(left the server)");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A long list of channel rules is sent as several embeds, every channel listed.</summary>
    [Fact]
    public async Task LogMessageViewChannels_LongList_IsPaged()
    {
        var channels = await this.OverrideChannelsAsync(150);

        var pages = await this.FollowUpPagesAsync(
            "log",
            SlashOption.Group("message", SlashOption.Subcommand("view_channels"))
        );

        pages[0]["author"]!["name"]!.GetValue<string>().ShouldBe("Message log channel rules");
        pages.Count.ShouldBeGreaterThan(1);
        var everyPage = string.Join(
            "\n",
            pages.Select(page => page["description"]!.GetValue<string>())
        );
        foreach (var channel in channels)
            everyPage.ShouldContain(
                $"<#{channel}> · ✖ Never log *(a thread, or a deleted channel)*"
            );
    }

    /// <summary>
    ///     Runs a ported view and returns the first embed of each message it sent: the reply, then its follow-ups.
    /// </summary>
    private async Task<IReadOnlyList<JsonNode>> FollowUpPagesAsync(
        string command,
        params SlashOption[] options
    )
    {
        var interaction = this._bot.RunSlashCommand(command, this.Guild.Admin, options);
        await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup);
        await this._bot.SettleAsync();
        return
        [
            .. this
                ._bot.Rest.Requests.Where(request =>
                    request.Path.Contains(interaction.Token, StringComparison.Ordinal)
                    && request.Json?["embeds"]?[0] is not null
                )
                .Select(request => request.Json!["embeds"]![0]!),
        ];
    }

    /// <summary>Gives <paramref name="count" /> members who left the server a mute in force, and returns their ids.</summary>
    private async Task<IReadOnlyList<ulong>> SeedMutesAsync(int count)
    {
        var muted = Enumerable
            .Range(0, count)
            .Select(i => 1_100_000_000_000_010_000 + (ulong)i)
            .ToArray();
        var setAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        foreach (var userId in muted)
            await database.Rows.SeedActiveMuteAsync(
                this.GuildId,
                new UserId(userId),
                new ModeratorId(this.Guild.Moderator.Id),
                setAt,
                20,
                new RoleId(this.Guild.KickerRoleId)
            );
        return muted;
    }

    private async Task<(FakeInteraction Command, JsonObject Message)> RunPagedAsync(
        FakeUser invoker,
        string command,
        params SlashOption[] options
    )
    {
        var interaction = this._bot.RunSlashCommand(command, invoker, options);
        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit);
        return (interaction, this._bot.ResponseMessageOf(interaction).ShouldNotBeNull());
    }

    /// <summary>Turns the message log on and gives <paramref name="count" /> extra channels a Never log rule.</summary>
    private async Task<IReadOnlyList<ulong>> OverrideChannelsAsync(int count)
    {
        await this._bot.ConfigureMessageLogAsync();
        var channels = this.AnswerForExtraChannels(count);
        foreach (var channel in channels)
            await this._bot.UpdateSettingAsync<MessageLogOverrides>(overrides =>
                overrides.With(new ChannelId(channel), ChannelRule.Never)
            );
        return channels;
    }

    /// <summary>
    ///     Makes <c>GET channels/{id}</c> answer for <paramref name="count" /> text channels the fake guild doesn't
    ///     list, so a View can show far more overrides than the fixed guild has channels.
    /// </summary>
    private IReadOnlyList<ulong> AnswerForExtraChannels(int count)
    {
        var ids = Enumerable.Range(0, count).Select(i => FirstExtraChannelId + (ulong)i).ToArray();
        var known = this
            .Guild.Channels.Concat(this.Guild.Threads)
            .ToDictionary(channel => channel.Id);
        this._bot.Rest.On(HttpMethod.Get, @"^channels/\d+$", request =>
        {
            var id = ulong.Parse(request.Path.Split('/')[1]);
            var channel = known.GetValueOrDefault(id)
                ?? (
                    ids.Contains(id)
                        ? new FakeChannel(id, $"extra-{id - FirstExtraChannelId}")
                        : null
                );
            return channel is null
                ? FakeDiscordRest.Error(HttpStatusCode.NotFound, 10003, "Unknown Channel")
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        this.Guild.ChannelJson(channel).ToJsonString(),
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
        });
        return ids;
    }
}
