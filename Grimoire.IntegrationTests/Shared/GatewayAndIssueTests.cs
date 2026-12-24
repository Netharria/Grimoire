// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Guild issue reports and their once-a-day throttle, and the gateway watchdog over the frames the timed transport
///     sees from the fake gateway. Urgent alerts go to <c>#general</c>; a manual clock replaces the system one.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class GatewayAndIssueTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly ManualTimeProvider _clock = new(
        new DateTimeOffset(2026, 10, 25, 10, 0, 0, TimeSpan.Zero)
    );
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private LiveGuildIssueIO Reporter =>
        (LiveGuildIssueIO)this._bot.Services.GetRequiredService<IGuildIssueIO>();

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
        {
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["channelId"] = new FakeGuild().General.Id.ToString(),
                }
            );
            builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(this._clock));
        });
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>An issue posts to the mod log once a day; repeats are counted in the next post and every time in the warnings.</summary>
    [Fact]
    public async Task AnIssue_PostsOncePerDay_AndCountsRepeats()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(new GuildId(this.Guild.Id));

        await this.Reporter.ReportAsync(issue);
        await this.Reporter.ReportAsync(issue);
        await this.Reporter.ReportAsync(issue);

        var first = await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith(issue.Summary, StringComparison.Ordinal) == true
        );
        first["author"]!["name"]!.GetValue<string>().ShouldBe("Setup problem");
        first["description"]!
            .GetValue<string>()
            .ShouldBe($"{issue.Summary}\n{ReportIssue.FixLine(issue)}");
        (await this.ModLogPostsAfterSettlingAsync(issue.Summary)).ShouldBe(1);

        this._clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        await this.Reporter.ReportAsync(issue);

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.EndsWith(
                    "\nThis happened 2 more times since it was last shown.",
                    StringComparison.Ordinal
                ) == true
        );
        await this._bot.RunEffectTickAsync<WarningReports>();
        (await database.Rows.AlertsAsync()).ShouldHaveSingleItem().Count.ShouldBe(4);
        var recorded = (
            await database.Rows.IssuesAsync(new GuildId(this.Guild.Id), this._clock.GetUtcNow())
        ).ShouldHaveSingleItem();
        recorded.Code.ShouldBe(issue.Code);
        recorded.Count.ShouldBe(4);
        recorded.LastSeen.ShouldBeGreaterThan(recorded.FirstSeen);
        IssueCheckJson.Parse(recorded.Check).ShouldBe(issue.Check);
    }

    [Fact]
    public async Task DifferentIssues_AreThrottledSeparately()
    {
        var guildId = new GuildId(this.Guild.Id);

        await this.Reporter.ReportAsync(GuildIssueCatalog.CannotReadAuditLog(guildId));
        await this.Reporter.ReportAsync(GuildIssueCatalog.MuteRoleMissing(guildId));

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith("I cannot read the audit log", StringComparison.Ordinal) == true
        );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith("The configured mute role no longer exists", StringComparison.Ordinal)
            == true
        );
    }

    /// <summary>When Discord asks for a reconnect, the bot resumes its session and keeps handling commands.</summary>
    [Fact]
    public async Task AReconnectRequest_IsResumed_AndCommandsStillWork()
    {
        this._bot.Gateway.RequestReconnect();

        (
            await GrimoireTestBot.EventuallyAsync(
                () =>
                    Task.FromResult(
                        this._bot.Gateway.SentByBot.Count(sent => sent["op"]?.GetValue<int>() == 6)
                    ),
                resumes => resumes > 0
            )
        ).ShouldBe(1);
        (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).ShouldNotBeNull();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A minute or more without a frame, then a resume, is recorded as a warning.</summary>
    [Fact]
    public async Task AResumeAfterAGap_IsRecordedAsAWarning()
    {
        this._clock.Advance(TimeSpan.FromSeconds(70));

        this._bot.Gateway.RequestReconnect();

        await GrimoireTestBot.EventuallyAsync(
            () =>
                Task.FromResult(
                    this._bot.Gateway.SentByBot.Count(sent => sent["op"]?.GetValue<int>() == 6)
                ),
            resumes => resumes > 0
        );
        await this._bot.SettleAsync();
        this._clock.Advance(GatewayState.ReportGapAfter);
        await this._bot.RunEffectTickAsync<GatewayWatchdog>();
        await this._bot.RunEffectTickAsync<WarningReports>();
        var occurrence = (await database.Rows.AlertsAsync()).ShouldHaveSingleItem();
        occurrence.AlertType.ShouldBe(nameof(AlertType.GatewayResumed));
        occurrence.SampleMessage.ShouldStartWith(
            "The Discord gateway was silent for 1 min 10 s, then the session resumed"
        );
    }

    /// <summary>
    ///     A connection Discord drops, with no reconnect, is noticed by its silence: the watchdog posts an urgent alert
    ///     once nothing has arrived for two minutes. The first minute is checked through the silence the gauge reads.
    /// </summary>
    [Fact]
    public async Task ADroppedConnection_IsAnUrgentAlertAfterTwoMinutesSilent()
    {
        this._bot.Gateway.HoldReconnects = true;
        this._bot.Gateway.CloseFromServer(4000);
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this._bot.Gateway.Connects),
            connects => connects > 1
        );

        this._clock.Advance(TimeSpan.FromMinutes(1));
        this._bot.Services.GetRequiredService<LiveGatewayHealthIO>()
            .SilentFor()
            .ShouldBeInRange(
                TimeSpan.FromMinutes(1),
                GatewayState.DownAfter - TimeSpan.FromTicks(1)
            );

        this._clock.Advance(TimeSpan.FromMinutes(2));
        await this._bot.RunEffectTickAsync<GatewayWatchdog>();

        (await this._bot.Rest.WaitForRequestAsync(this.IsUrgentPost)).Json!["content"]!
            .GetValue<string>()
            .ShouldBe(
                "**[URGENT]** GatewayDisconnected\nNo data from the Discord gateway for 3 minutes. Events in this "
                    + "time are being missed."
            );
    }

    private bool IsUrgentPost(RecordedRequest request) =>
        request.Method == HttpMethod.Post
        && request.Path == $"channels/{this.Guild.General.Id}/messages"
        && request.Body?.Contains("[URGENT]", StringComparison.Ordinal) == true;

    private async Task<int> ModLogPostsAfterSettlingAsync(string text)
    {
        await this._bot.SettleAsync();
        return this._bot.Rest.Requests.Count(request =>
            this._bot.IsModLogPost(request)
            && request.Body?.Contains(text, StringComparison.Ordinal) == true
        );
    }
}
