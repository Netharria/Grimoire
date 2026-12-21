// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Setup problems beyond <see cref="GatewayAndIssueTests" />: the once-a-day throttle per guild, and what happens
///     when the mod log is unset or gone. Two guilds, with a manual clock.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class GuildIssueThrottleTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 10, 25, 10, 0, 0, TimeSpan.Zero));
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeGuild SecondGuild => this._bot.SecondGuild!;
    private LiveGuildIssueIO Reporter => (LiveGuildIssueIO)this._bot.Services.GetRequiredService<IGuildIssueIO>();

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true, configureHost: builder =>
            builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(this._clock)));
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Repeats the same day aren't posted again, but each one counts in the warning row.</summary>
    [Fact]
    public async Task RepeatsTheSameDay_AreNotPosted_ButAreCounted()
    {
        await this._bot.ConfigureModerationAsync();
        var issue = GuildIssueCatalog.CannotReadAuditLog(new GuildId(Guild.Id));

        await Reporter.ReportAsync(issue);
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()?.StartsWith(issue.Summary, StringComparison.Ordinal) == true);
        await Reporter.ReportAsync(issue);
        await Reporter.ReportAsync(issue);

        (await PostsWithinAsync(Guild.ModLog, issue.Summary)).ShouldBe(1);
        (await FlushedOccurrenceAsync("audit-log.forbidden", 3)).GuildIds
            .ShouldBe([new GuildId(Guild.Id)]);
        this._bot.Logs.Events.Count(logEvent =>
                logEvent.MessageTemplate.Text == "Guild {GuildId} has a setup problem: {Code}")
            .ShouldBe(3);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The same problem in another guild is posted there; guilds are throttled separately.</summary>
    [Fact]
    public async Task TheSameProblemInAnotherGuild_IsPostedThereToo()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureModerationAsync(SecondGuild);
        var first = GuildIssueCatalog.CannotReadAuditLog(new GuildId(Guild.Id));
        var second = GuildIssueCatalog.CannotReadAuditLog(new GuildId(SecondGuild.Id));

        await Reporter.ReportAsync(first);
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()?.StartsWith(first.Summary, StringComparison.Ordinal) == true);
        await Reporter.ReportAsync(second);

        var post = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                       && request.Path ==
                                                                       $"channels/{SecondGuild.ModLog.Id}/messages");
        post.Json!["embeds"]![0]!["description"]!.GetValue<string>().ShouldStartWith(second.Summary);
        (await PostsWithinAsync(Guild.ModLog, first.Summary)).ShouldBe(1);
    }

    /// <summary>With no mod log set, a setup problem posts nothing; it is only logged and counted.</summary>
    [Fact]
    public async Task WithoutAModLog_NothingIsPosted_ButTheProblemIsLoggedAndCounted()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(new GuildId(Guild.Id));

        await Reporter.ReportAsync(issue);

        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Post
                                                           && request.Path.StartsWith("channels/",
                                                               StringComparison.Ordinal))).ShouldBeFalse();
        this._bot.Logs.Events.ShouldContain(logEvent =>
            logEvent.MessageTemplate.Text == "Guild {GuildId} has a setup problem: {Code}");
        await FlushedOccurrenceAsync("audit-log.forbidden", 1);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Once a mod log is set, the problem is shown the same day.</summary>
    [Fact]
    public async Task AProblemWithNowhereToGo_IsShownOnceAModLogIsSet()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(new GuildId(Guild.Id));
        await Reporter.ReportAsync(issue);
        (await PostsWithinAsync(Guild.ModLog, issue.Summary)).ShouldBe(0);

        await this._bot.ConfigureModerationAsync();
        await Reporter.ReportAsync(issue);

        (await this._bot.Rest.ReceivesRequestWithinAsync(request => this._bot.IsModLogPost(request)
                                                                    && request.Body?.Contains(issue.Summary,
                                                                        StringComparison.Ordinal) == true,
            TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    /// <summary>
    ///     With the mod log set to a channel that was deleted, the guild can't be told. The missing log is recorded as
    ///     its own issue, <c>log.channel-missing:Moderation</c>, without a post; only the daily warning report shows it.
    /// </summary>
    [Fact]
    public async Task ADeletedModLog_IsRecordedAsItsOwnIssue_AndOnlyInTheDailyReport()
    {
        const ulong deletedChannel = 1_100_000_000_000_000_298;
        await this._bot.ConfigureModerationAsync();
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.Moderation,
            new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(deletedChannel),
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        await Reporter.ReportAsync(GuildIssueCatalog.MuteRoleMissing(new GuildId(Guild.Id)));

        (await FlushedOccurrenceAsync("log.channel-missing:Moderation", 1)).SampleMessage
            .ShouldContain($"<#{deletedChannel}>");
        await FlushedOccurrenceAsync("mute.role-missing", 1);
        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Post
                                                           && request.Path.StartsWith("channels/",
                                                               StringComparison.Ordinal))).ShouldBeFalse();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.GuildIssues.AsNoTracking().Select(issue => issue.Code)
                .ToListAsync(TestContext.Current.CancellationToken))
            .ShouldBe(["log.channel-missing:Moderation", "mute.role-missing"], true);
    }

    /// <summary>Writes the batched warnings until the guild issue row with the code has reached the count, and returns it.</summary>
    private async Task<AlertOccurrence> FlushedOccurrenceAsync(string code, int count)
        => (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await this._bot.RunEffectTickAsync<WarningReports>();
            await using var dbContext = database.CreateDbContext();
            return await dbContext.AlertOccurrences.AsNoTracking()
                .Where(row => row.AlertType == nameof(AlertType.GuildIssue) && row.Discriminator == code)
                .ToListAsync(TestContext.Current.CancellationToken);
        }, rows => rows.Sum(row => row.Count) >= count)).ShouldHaveSingleItem();
    private async Task<int> PostsWithinAsync(FakeChannel channel, string text)
    {
        await this._bot.SettleAsync();
        return this._bot.Rest.Requests.Count(request => request.Method == HttpMethod.Post
                                                        && request.Path == $"channels/{channel.Id}/messages"
                                                        && request.Body?.Contains(text, StringComparison.Ordinal) ==
                                                        true);
    }
}
