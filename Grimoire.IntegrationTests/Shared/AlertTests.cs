// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Events;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Urgent alerts end to end: posted at once to <c>channelId</c>, here <c>#general</c>, by
///     <see cref="UrgentAlertPoster" />, with a five-minute cooldown per problem that a failed post doesn't take. A
///     manual clock replaces the system one.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class AlertTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    /// <summary>A channel id that no guild has, standing in for a deleted channel.</summary>
    private const ulong DeletedChannelId = 1_100_000_000_000_000_299;

    private static readonly DateTimeOffset _start = new(2026, 10, 25, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _clock = new(_start);
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Starts the bot, or disposes it and starts a new one on the same database and clock.</summary>
    private async Task StartAsync(bool urgentChannel = true, ulong? channel = null)
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
        {
            var guild = new FakeGuild();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["channelId"] = urgentChannel ? (channel ?? guild.General.Id).ToString() : null,
                    ["warningChannelId"] = guild.Announcements.Id.ToString(),
                }
            );
            builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(this._clock));
        });
    }

    private void Send(Alert alert) =>
        this._bot.Services.GetRequiredService<IAlertIO>().Send(alert).Run();

    [Fact]
    public async Task AnUrgentAlert_IsPostedAtOnce()
    {
        Send(Urgent("disc", "it broke"));

        (await WaitForPostAsync(Guild.General))["content"]!
            .GetValue<string>()
            .ShouldBe($"**[URGENT]** Unavailable `disc` (guild {Guild.Id})\nit broke");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A post that times out loses that alert only; the queue keeps reading.</summary>
    [Fact]
    public async Task AfterAPostTimesOut_LaterAlertsAreStillPosted()
    {
        var timedOut = this._bot.Rest.TimeOutOnce(
            HttpMethod.Post,
            $"channels/{Guild.General.Id}/messages"
        );

        Send(Urgent("first", "times out"));
        await timedOut.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Send(Urgent("second", "after the timeout"));

        await WaitForPostAsync(Guild.General, "after the timeout");
    }

    /// <summary>The same problem posts once per cooldown, and the next post says how many repeats it held back.</summary>
    [Fact]
    public async Task RepeatsOfTheSameProblem_AreHeldBack_ThenCounted()
    {
        Send(Urgent("disc", "first"));
        await WaitForPostAsync(Guild.General);

        Send(Urgent("disc", "second"));
        Send(Urgent("disc", "third"));
        Send(Urgent("marker", "processed"));
        await WaitForPostAsync(Guild.General, "processed");
        this._bot.Rest.Requests.ShouldNotContain(request =>
            IsPost(Guild.General, "second")(request) || IsPost(Guild.General, "third")(request)
        );

        this._clock.Advance(TimeSpan.FromMinutes(6));
        Send(Urgent("disc", "fourth"));

        (await WaitForPostAsync(Guild.General, "fourth"))["content"]!
            .GetValue<string>()
            .ShouldStartWith(
                $"**[URGENT]** Unavailable `disc` (guild {Guild.Id}) — repeated 2 more times since the last alert"
            );
    }

    [Fact]
    public async Task DifferentProblems_AreNotHeldBackByEachOther()
    {
        Send(Urgent("one", "first"));
        await WaitForPostAsync(Guild.General, "first");

        Send(Urgent("two", "second"));

        await WaitForPostAsync(Guild.General, "second");
    }

    [Fact]
    public async Task WithoutAnUrgentChannel_NothingIsPosted()
    {
        await StartAsync(false);

        Send(Urgent("disc", "it broke"));

        (await this._bot.SentAfterSettlingAsync(IsPost(null, "it broke"))).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingUrgentChannel_IsLogged()
    {
        await StartAsync(channel: DeletedChannelId);

        Send(Urgent("disc", "it broke"));

        (
            await this._bot.Logs.WaitForAsync(
                logEvent =>
                    logEvent.MessageTemplate.Text
                    == "Urgent alert channel {Channel} not found; {AlertType} lost",
                TimeSpan.FromSeconds(10)
            )
        ).Level.ShouldBe(LogEventLevel.Warning);
        (await this._bot.SentAfterSettlingAsync(IsPost(null, "it broke"))).ShouldBeFalse();
    }

    /// <summary>An urgent post Discord refuses is logged with its reason, and nothing alerts about the alert.</summary>
    [Fact]
    public async Task AnUrgentPostThatIsRefused_IsLogged_AndNotAlertedAbout()
    {
        this._bot.Rest.On(HttpMethod.Post, $"channels/{Guild.General.Id}/messages", _ =>
            FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
        );

        Send(Urgent("disc", "it broke"));

        await this._bot.Logs.WaitForAsync(
            logEvent =>
                logEvent.MessageTemplate.Text.StartsWith(
                    "Urgent alert channel {Channel} refused the post",
                    StringComparison.Ordinal
                ),
            TimeSpan.FromSeconds(10)
        );
        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(request =>
                request.Method == HttpMethod.Post
                && request.Path.StartsWith("channels/", StringComparison.Ordinal)
            )
            .ShouldBe(1, "only the refused post, with no alert about it");
    }

    [Fact]
    public async Task AfterARefusedPost_TheNextRepeatIsPosted_WithTheRefusedOneCounted()
    {
        this._bot.Rest.FailOnce(
            HttpMethod.Post,
            $"channels/{Guild.General.Id}/messages",
            FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
        );
        Send(Urgent("disc", "refused"));
        await this._bot.Logs.WaitForAsync(
            logEvent =>
                logEvent.MessageTemplate.Text.StartsWith(
                    "Urgent alert channel {Channel} refused the post",
                    StringComparison.Ordinal
                ),
            TimeSpan.FromSeconds(10)
        );

        Send(Urgent("disc", "retried"));

        (await WaitForPostAsync(Guild.General, "retried"))["content"]!
            .GetValue<string>()
            .ShouldContain("repeated 1 more time since the last alert");
    }

    /// <summary>The cooldown is in memory, so after a restart the same problem posts at once with no count.</summary>
    [Fact]
    public async Task AfterARestart_TheCooldownStartsEmpty()
    {
        Send(Urgent("disc", "before"));
        await WaitForPostAsync(Guild.General, "before");
        Send(Urgent("disc", "held back"));
        (
            await this._bot.SentAfterSettlingAsync(IsPost(Guild.General, "held back"))
        ).ShouldBeFalse();

        await StartAsync();
        Send(Urgent("disc", "after"));

        (await WaitForPostAsync(Guild.General, "after"))["content"]!
            .GetValue<string>()
            .ShouldBe($"**[URGENT]** Unavailable `disc` (guild {Guild.Id})\nafter");
    }

    /// <summary>
    ///     With the poster held on one post, the queue takes 256 urgent alerts and drops the rest, logging each drop;
    ///     the queued ones are still tried.
    /// </summary>
    [Fact]
    public async Task AFullQueue_DropsAndLogsNewAlerts_AndKeepsTheQueuedOnes()
    {
        var posting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        this._bot.Rest.On(HttpMethod.Post, $"channels/{Guild.General.Id}/messages", _ =>
        {
            posting.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
            return FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions");
        });
        Send(Urgent("disc", "holds the poster"));
        await posting.Task.WaitAsync(
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken
        );

        foreach (var i in Enumerable.Range(0, LiveAlertIO.QueueCapacity + 10))
            Send(Urgent($"flood {i}", "flood"));

        this._bot.Logs.Events.Count(logEvent =>
                logEvent.MessageTemplate.Text
                == "Dropped urgent alert {AlertType}: the queue is full"
            )
            .ShouldBe(10);
        release.Set();
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this._bot.Rest.Requests.Count(IsPost(Guild.General, "flood"))),
            posts => posts == LiveAlertIO.QueueCapacity
        );
    }

    /// <summary>
    ///     A command's alert does not depend on its error reply: it goes out even when the reply fails because the
    ///     response was deleted. It names the command and the guild.
    /// </summary>
    [Fact]
    public async Task ACommandThatFails_RaisesAnUrgentAlert_EvenWhenTheErrorReplyFails()
    {
        await this._bot.SetModuleAsync(Module.Moderation, true);
        foreach (var method in new[] { HttpMethod.Patch, HttpMethod.Post })
            this._bot.Rest.On(method, @"webhooks/\d+/[^/]+(/messages/@original)?", _ =>
                FakeDiscordRest.Error(HttpStatusCode.NotFound, 10015, "Unknown Webhook")
            );
        await database.Rows.Execute(SharedRows.HideSins);
        try
        {
            this._bot.RunSlashCommand(
                "user_info",
                Guild.Admin,
                SlashOption.User("user", Guild.User1)
            );

            (await WaitForPostAsync(Guild.General, "UnhandledException"))["content"]!
                .GetValue<string>()
                .ShouldStartWith(
                    $"**[URGENT]** UnhandledException `UserInfo` (guild {Guild.Id})\n"
                );
        }
        finally
        {
            await database.Rows.Execute(SharedRows.RestoreSins);
        }
    }

    private static Alert Urgent(string discriminator, string message) =>
        new()
        {
            Severity = AlertSeverity.Urgent,
            Type = AlertType.Unavailable,
            Discriminator = Some(discriminator),
            Message = message,
            Guild = Some(new GuildId(new FakeGuild().Id)),
        };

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
}
