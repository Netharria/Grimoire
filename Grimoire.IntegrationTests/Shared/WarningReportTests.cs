// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Warnings end to end: batched in memory, written to <c>AlertOccurrences</c> and posted once a day to
///     <c>warningChannelId</c>, here <c>#news</c>, by <see cref="WarningReports" />, whose ticks the tests run by hand.
///     The report is due at 09:00 and the clock starts at 10:00: a tick writes and reports, unless a test moves the
///     report time. The restart cases start a new bot on the same database and the same manual clock.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class WarningReportTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    /// <summary>A channel id that no guild has, standing in for a deleted channel.</summary>
    private const ulong DeletedChannelId = 1_100_000_000_000_000_299;

    private static readonly DateTimeOffset _start = new(2026, 10, 25, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _clock = new(_start);
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private string ReportPath => $"channels/{Guild.Announcements.Id}/messages";

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Starts the bot, or disposes it and starts a new one on the same database and clock.</summary>
    private async Task StartAsync(
        bool warningChannel = true,
        ulong? channel = null,
        string? reportTime = null
    )
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
        {
            var guild = new FakeGuild();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["channelId"] = guild.General.Id.ToString(),
                    ["warningChannelId"] = warningChannel
                        ? (channel ?? guild.Announcements.Id).ToString()
                        : null,
                    ["warningReportTimeUtc"] = reportTime,
                }
            );
            builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(this._clock));
        });
    }

    private void Send(Alert alert) =>
        this._bot.Services.GetRequiredService<IAlertIO>().Send(alert).Run();

    private Task TickAsync() => this._bot.RunEffectTickAsync<WarningReports>();

    /// <summary>Warnings aren't posted. They're written to the database, and the daily report posts them once.</summary>
    [Fact]
    public async Task Warnings_AreWritten_ThenReportedOnceADay()
    {
        Send(Warning("slow"));
        Send(Warning("slow"));
        (await this._bot.SentAfterSettlingAsync(IsPost(null, "slow"))).ShouldBeFalse();

        await TickAsync();

        var report = (await WaitForPostAsync(Guild.Announcements))["embeds"]![0]!;
        report["title"]!.GetValue<string>().ShouldBe("Daily warning report, 2026-10-25");
        report["description"]!.GetValue<string>().ShouldStartWith("**2×** SlowCommand `slow`");
        report["footer"]!["text"]!.GetValue<string>().ShouldBe("1 kind of warning, 2 in all");
        var occurrence = (await OccurrencesAsync()).ShouldHaveSingleItem();
        (
            occurrence.AlertType,
            occurrence.Discriminator,
            occurrence.Count,
            occurrence.ReportedAt
        ).ShouldBe(("SlowCommand", "slow", 2, _start));

        Send(Warning("slow"));
        await TickAsync();
        this._bot.Rest.Requests.Count(request => request.Path == ReportPath)
            .ShouldBe(1, "the report is posted once a day");
        (await OccurrencesAsync()).Count.ShouldBe(2, "a reported row is never added to");
    }

    /// <summary>Repeats in two guilds add to one row, and the report shows the count and both guilds.</summary>
    [Fact]
    public async Task RepeatsInTwoGuilds_AddToOneRow_AndTheReportShowsBoth()
    {
        await StartAsync(reportTime: "23:00");
        var otherGuild = new GuildId(Guild.Id + 1_000);
        Send(Warning("slow"));
        await TickAsync();

        this._clock.Advance(TimeSpan.FromMinutes(10));
        Send(Warning("slow"));
        Send(Warning("slow", otherGuild));
        await TickAsync();

        var row = (await OccurrencesAsync()).ShouldHaveSingleItem();
        row.Count.ShouldBe(3);
        row.GuildIds.Select(id => new GuildId(unchecked((ulong)id)))
            .ShouldBe([new GuildId(Guild.Id), otherGuild]);
        (row.FirstSeen, row.LastSeen).ShouldBe((_start, _start + TimeSpan.FromMinutes(10)));
        row.ReportedAt.ShouldBeNull();

        this._clock.Advance(TimeSpan.FromHours(13));
        await TickAsync();

        var report = (await WaitForPostAsync(Guild.Announcements))["embeds"]![0]!;
        var description = report["description"]!.GetValue<string>();
        description.ShouldStartWith("**3×** SlowCommand `slow`");
        description.ShouldContain("· 2 guilds");
        description.ShouldContain("> it was slow");
        report["footer"]!["text"]!.GetValue<string>().ShouldBe("1 kind of warning, 3 in all");
        (await OccurrencesAsync())
            .ShouldHaveSingleItem()
            .ReportedAt.ShouldBe(this._clock.GetUtcNow());
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A report with more kinds than the embed shows attaches every one as a file, and still marks them all.</summary>
    [Fact]
    public async Task ALongReport_AttachesTheFullReport_AndSaysHowManyMore()
    {
        foreach (var i in Enumerable.Range(0, AlertMessages.MaxEntries + 5))
            Send(Warning($"kind {i:D2}"));

        await TickAsync();

        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == ReportPath
        );
        var description = post.Json!["embeds"]![0]!["description"]!.GetValue<string>();
        description.ShouldEndWith("…and 5 more, in the attached file.");
        Regex.Count(description, @"\*\*\d+×\*\* SlowCommand").ShouldBe(AlertMessages.MaxEntries);
        var (name, text) = post.Files.ShouldHaveSingleItem();
        name.ShouldBe("warning-report-2026-10-25.md");
        foreach (var i in Enumerable.Range(0, AlertMessages.MaxEntries + 5))
            text.ShouldContain($"SlowCommand `kind {i:D2}`");
        (await OccurrencesAsync()).ShouldAllBe(occurrence => occurrence.ReportedAt == _start);
    }

    [Fact]
    public async Task TheReport_WaitsForItsTimeOfDay()
    {
        await StartAsync(reportTime: "11:00");
        Send(Warning("slow"));

        await TickAsync();
        (await OccurrencesAsync()).ShouldHaveSingleItem().ReportedAt.ShouldBeNull();
        (await this._bot.SentAfterSettlingAsync(IsPost(Guild.Announcements, ""))).ShouldBeFalse();

        this._clock.Advance(TimeSpan.FromHours(1));
        await TickAsync();
        await WaitForPostAsync(Guild.Announcements);
    }

    /// <summary>
    ///     Without a warning channel nothing is posted, the rows stay open, and the day is still marked done. The
    ///     once-a-day pruning shows it: a row past retention survives a second tick the same day and is deleted on the
    ///     next day's tick.
    /// </summary>
    [Fact]
    public async Task WithoutAWarningChannel_NoReportIsPosted_AndTheDayIsStillDone()
    {
        await StartAsync(false);
        Send(Warning("slow"));
        await TickAsync();
        (await this._bot.SentAfterSettlingAsync(IsPost(null, ""))).ShouldBeFalse();
        (await OccurrencesAsync()).ShouldHaveSingleItem().ReportedAt.ShouldBeNull();

        await SeedOccurrenceAsync("old", _start - TimeSpan.FromDays(31));
        await TickAsync();
        (await OccurrencesAsync()).Count.ShouldBe(
            2,
            "the day was already done, so nothing was pruned"
        );

        this._clock.Advance(TimeSpan.FromDays(1));
        await TickAsync();
        (await OccurrencesAsync()).ShouldHaveSingleItem().Discriminator.ShouldBe("slow");
    }

    /// <summary>A warning channel that no longer exists is logged each tick; the rows stay open for the next tick.</summary>
    [Fact]
    public async Task AMissingWarningChannel_IsLogged_AndKeepsRowsOpen()
    {
        await StartAsync(channel: DeletedChannelId);
        Send(Warning("slow"));

        await TickAsync();

        this._bot.Logs.Events.ShouldContain(logEvent =>
            logEvent.MessageTemplate.Text == "Warning channel {Channel} not found; the report waits"
        );
        (await OccurrencesAsync()).ShouldHaveSingleItem().ReportedAt.ShouldBeNull();
        (
            await this._bot.SentAfterSettlingAsync(IsPost(null, "Daily warning report"))
        ).ShouldBeFalse();
    }

    /// <summary>A warning channel Discord refuses fails each try, after its backoff, and the rows stay open.</summary>
    [Fact]
    public async Task ARefusedWarningChannel_FailsEachTry_AndKeepsRowsOpen()
    {
        this._bot.Rest.On(HttpMethod.Post, ReportPath, _ =>
            FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
        );
        Send(Warning("slow"));

        foreach (var _ in Enumerable.Range(0, 3))
        {
            await TickAsync();
            this._clock.Advance(TimeSpan.FromMinutes(5));
        }

        this._bot.Rest.Requests.Count(request =>
                request.Method == HttpMethod.Post && request.Path == ReportPath
            )
            .ShouldBe(3);
        (await OccurrencesAsync())
            .Single(row => row.AlertType == nameof(AlertType.SlowCommand))
            .ReportedAt.ShouldBeNull();
    }

    /// <summary>A written warning survives a restart and is in the report.</summary>
    [Fact]
    public async Task AWrittenWarning_SurvivesARestart()
    {
        await StartAsync(reportTime: "11:00");
        Send(Warning("before restart"));
        await TickAsync();

        await StartAsync();
        await TickAsync();

        (await WaitForPostAsync(Guild.Announcements))["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldStartWith("**1×** SlowCommand `before restart`");
    }

    /// <summary>A warning still in memory when the bot stops is written by the worker's shutdown.</summary>
    [Fact]
    public async Task AnUnwrittenWarning_IsWrittenAtShutdown()
    {
        await StartAsync(reportTime: "23:00");
        await this._bot.StartBackgroundServiceAsync<WarningReports>();
        Send(Warning("before restart"));

        await StartAsync(reportTime: "23:00");

        var row = (await OccurrencesAsync()).ShouldHaveSingleItem();
        (row.AlertType, row.Discriminator).ShouldBe(("SlowCommand", "before restart"));
    }

    /// <summary>After today's report, a restart doesn't post a second report the same day.</summary>
    [Fact]
    public async Task AfterTodaysReport_ARestartDoesNotPostASecondOne()
    {
        Send(Warning("first"));
        await TickAsync();
        await WaitForPostAsync(Guild.Announcements, "first");

        await StartAsync();
        Send(Warning("second"));
        this._clock.Advance(TimeSpan.FromMinutes(1));
        await TickAsync();

        (
            await this._bot.SentAfterSettlingAsync(
                IsPost(Guild.Announcements, "Daily warning report")
            )
        ).ShouldBeFalse();
        (await OccurrencesAsync())
            .Single(row => row.Discriminator == "second")
            .ReportedAt.ShouldBeNull();
    }

    private static Alert Warning(string discriminator, GuildId? guild = null) =>
        new()
        {
            Severity = AlertSeverity.Warning,
            Type = AlertType.SlowCommand,
            Discriminator = Some(discriminator),
            Message = "it was slow",
            Guild = Some(guild ?? new GuildId(new FakeGuild().Id)),
        };

    private async Task SeedOccurrenceAsync(string discriminator, DateTimeOffset lastSeen)
    {
        (
            await database.Rows.Execute(
                AlertSql.Add(
                    new PendingWarning(
                        AlertKey.Of(AlertType.SlowCommand, Some(discriminator), None),
                        AlertType.SlowCommand,
                        Some(discriminator),
                        None,
                        "seeded",
                        AlertTestHelpers.Count(1),
                        lastSeen,
                        lastSeen,
                        Seq<GuildId>()
                    )
                )
            )
        ).ShouldBe(1);
    }

    private async Task<JsonNode> WaitForPostAsync(FakeChannel channel, string? containing = null) =>
        (
            await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{channel.Id}/messages"
                && (
                    containing is null
                    || request.Body?.Contains(containing, StringComparison.Ordinal) == true
                )
            )
        ).Json!;

    /// <summary>Whether a message containing the text is posted, in the channel or, with none given, in any channel.</summary>
    private static Func<RecordedRequest, bool> IsPost(FakeChannel? channel, string containing) =>
        request =>
            request.Method == HttpMethod.Post
            && (
                channel is null
                    ? request.Path.StartsWith("channels/", StringComparison.Ordinal)
                    : request.Path == $"channels/{channel.Id}/messages"
            )
            && request.Body?.Contains(containing, StringComparison.Ordinal) == true;

    private async Task<List<AlertSql.Row>> OccurrencesAsync() =>
        [.. await database.Rows.AlertsAsync()];
}
