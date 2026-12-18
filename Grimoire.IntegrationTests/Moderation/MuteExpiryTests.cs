// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     The mute processor, the rejoin handler and the startup check against the real host. The rules are
///     unit-tested (<c>MuteProcessorTests</c>, <c>MuteRejoinedTests</c>, <c>MuteRestoreTests</c>); these keep the
///     smoke tests and what only the live edge can show: the persisted retry state, the guild filter,
///     Discord's own retry of a timed-out call, the real timer, and the gateway's join and guild download.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class MuteExpiryTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        this._muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await Settings.SetMuteRole(GuildId, new ModeratorId(Guild.Owner.Id), new RoleId(this._muteRoleId)))
            .ShouldBeSaved();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The smoke test: the role comes off, the member and the mod log are told, it's Expired.</summary>
    [Fact]
    public async Task ExpiredMute_RemovesTheRole_TellsEveryone_AndRecordsIt()
    {
        await MuteByHandAsync(Guild.User1, true);

        await this._bot.RunEffectTickAsync<MuteProcessor>();

        this._bot.Rest.Requests.Single(IsRoleRevoke(Guild.User1)).AuditLogReason.ShouldBe("Mute expired");
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        var dm = await this._bot.Rest.WaitForRequestAsync(IsDmTo(Guild.User1));
        dm.Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe($"Your mute in **{Guild.Name}** has ended.");
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     == $"Mute on {Guild.User1.Mention} has expired.");
        (await StateAsync(Guild.User1)).State.ShouldBe("Expired");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The try is counted on the row, and a second tick before its time doesn't try again.</summary>
    [Fact]
    public async Task ARefusedRevoke_IsRecordedOnTheRow_AndWaitsItsTurn()
    {
        var aboveTheBot = this._bot.Rest.CreateRole("Muted above", 0, FakeGuild.RoleAboveTheBot);
        await MuteByHandAsync(Guild.User1, true, aboveTheBot);

        await this._bot.RunEffectTickAsync<MuteProcessor>();
        await this._bot.RunEffectTickAsync<MuteProcessor>();

        var row = await StateAsync(Guild.User1);
        (row.State, row.Attempts, row.LastFailure).ShouldBe(("Active", 1, "Refused"));
        row.NextAttemptAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30));
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(aboveTheBot);
        this._bot.Rest.Requests.Count(IsRoleRevoke(Guild.User1)).ShouldBe(1, "the second tick is before its next try");
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
            ?.Contains(Guild.User1.Mention, StringComparison.Ordinal) == true);
    }

    /// <summary>A mute in a guild the bot isn't in is never selected, and stays as it is.</summary>
    [Fact]
    public async Task ExpiredMute_InAGuildTheBotLeft_IsKept()
    {
        await MuteByHandAsync(Guild.User1, true, guildId: new GuildId(1_100_000_000_000_000_999), giveRole: false);
        await this._bot.SettleAsync();
        var requestsBefore = this._bot.Rest.Requests.Count;

        await this._bot.RunEffectTickAsync<MuteProcessor>();

        (await StateAsync(Guild.User1)).State.ShouldBe("Active");
        this._bot.Rest.Requests.Count.ShouldBe(requestsBefore);
    }

    /// <summary>A mute in a server Discord says the bot left expires at its end with BotRemoved; nothing is sent.</summary>
    [Fact]
    public async Task AMuteInAServerTheBotLeft_ExpiresAtItsEnd()
    {
        await MuteByHandAsync(Guild.User1, true, guildId: new GuildId(1_100_000_000_000_000_999), giveRole: false);
        var postsBefore = this._bot.Rest.Requests.Count(request => request.Method == HttpMethod.Post);

        await this._bot.RunEffectTickAsync<StrandedItemsService>();

        var row = await StateAsync(Guild.User1);
        (row.State, row.LastFailure).ShouldBe(("Expired", "BotRemoved"));
        this._bot.Rest.Requests.ShouldContain(request => request.Path == "guilds/1100000000000000999");
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        this._bot.Rest.Requests.Count(request => request.Method == HttpMethod.Post).ShouldBe(postsBefore);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     The bot is invited back after a mute ended while it was away, and the mute role has changed since: <c>/Unmute</c>
    ///     takes off the role that mute gave, and the moderators were told on the rejoin.
    /// </summary>
    [Fact]
    public async Task Unmute_AfterAMuteExpiredWhileTheBotWasAway_TakesTheRoleOff()
    {
        await MuteByHandAsync(Guild.User1, true);
        await using (var settingsContext = database.CreateSettingsDbContext())
            await settingsContext.Mutes.ExecuteUpdateAsync(update => update
                .SetProperty(mute => mute.State, "Expired")
                .SetProperty(mute => mute.EndedAt, mute => mute.EndTime)
                .SetProperty(mute => mute.LastFailure, "BotRemoved"), Token);
        var newRole = this._bot.Rest.CreateRole("Muted again");
        (await Settings.SetMuteRole(GuildId, new ModeratorId(Guild.Owner.Id), new RoleId(newRole), TestContext.Current.CancellationToken)).ShouldBeSaved();

        this._bot.Gateway.Dispatch("GUILD_DELETE", new JsonObject { ["id"] = FakeUser.Snowflake(Guild.Id) });
        await this._bot.SettleAsync();
        this._bot.Gateway.Dispatch("GUILD_CREATE", Guild.GuildCreatePayload());
        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            ?.StartsWith("While I was away, 1 mute ended", StringComparison.Ordinal) == true);

        await this._bot.RunSlashCommandAndWaitAsync("unmute", Guild.Moderator, SlashOption.User("user", Guild.User1));

        this._bot.Rest.Requests.Any(IsRoleRevoke(Guild.User1)).ShouldBeTrue();
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        (await StateAsync(Guild.User1)).State.ShouldBe("Expired");
    }

    /// <summary>A timed-out revoke is retried, and both mutes end in the same tick.</summary>
    [Fact]
    public async Task ATimedOutRevoke_IsRetried_AndTheOthersAreStillHandled()
    {
        await MuteByHandAsync(Guild.User1, true);
        await MuteByHandAsync(Guild.Admin, true);
        var timedOut = this._bot.Rest.TimeOutOnce(HttpMethod.Delete,
            $"guilds/{Guild.Id}/members/{Guild.User1.Id}/roles/{this._muteRoleId}");

        await this._bot.RunEffectTickAsync<MuteProcessor>();

        timedOut.IsCompleted.ShouldBeTrue();
        Guild.GetMember(Guild.Admin).RoleIds.ShouldNotContain(this._muteRoleId);
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        (await StateAsync(Guild.User1)).State.ShouldBe("Expired");
        (await StateAsync(Guild.Admin)).State.ShouldBe("Expired");
    }

    /// <summary>The real timer picks up an expired mute without being ticked by hand.</summary>
    [Fact]
    public async Task TheRealTimer_ExpiresMutes()
    {
        await MuteByHandAsync(Guild.User1, true);

        await this._bot.StartBackgroundServiceAsync<MuteProcessor>();

        (await GrimoireTestBot.EventuallyAsync(async () => (await StateAsync(Guild.User1)).State,
                state => state == "Expired", TimeSpan.FromSeconds(15)))
            .ShouldBe("Expired");
    }

    /// <summary>
    ///     The smoke test for the rejoin: leaving and rejoining doesn't escape a mute. The mute stays Active while they're
    ///     gone, and the role comes back when they return.
    /// </summary>
    [Fact]
    public async Task LeavingAndRejoining_DuringAMute_GivesTheRoleBack()
    {
        await MuteByHandAsync(Guild.User1, false);
        this._bot.MemberLeaves(Guild.User1);
        await this._bot.SettleAsync();

        await this._bot.RunEffectTickAsync<MuteProcessor>();
        (await StateAsync(Guild.User1)).State.ShouldBe("Active", "leaving doesn't end a mute");

        this._bot.MemberJoins(Guild.User1);

        var grant = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                                        && request.Path ==
                                                                        $"guilds/{Guild.Id}/members/{Guild.User1.Id}/roles/{this._muteRoleId}");
        grant.AuditLogReason.ShouldBe("Rejoined while muted");
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{Guild.User1.Mention} rejoined while muted; the mute role is back on.");
        (await StateAsync(Guild.User1)).State.ShouldBe("Active");
    }

    /// <summary>
    ///     The smoke test for the startup check: a member whose mute is in force but who lacks the role, having
    ///     rejoined while the bot was offline, gets it back at the next guild download.
    /// </summary>
    [Fact]
    public async Task TheStartupCheck_GivesTheRoleBack_AfterARestart()
    {
        var muteRole = Guild.KickerRoleId;
        (await Settings.SetMuteRole(GuildId, new ModeratorId(Guild.Owner.Id), new RoleId(muteRole), Token))
            .ShouldBeSaved();
        await MuteByHandAsync(Guild.User1, false, muteRole, giveRole: false);

        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);

        var grant = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                                        && request.Path ==
                                                                        $"guilds/{Guild.Id}/members/{Guild.User1.Id}/roles/{muteRole}");
        grant.AuditLogReason.ShouldBe(MuteRestore<GrimoireRuntime>.AuditReason);
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{Guild.User1.Mention} rejoined while I was offline; the mute role is back on.");
    }

    /// <summary>Records an applied mute the way <c>/Mute</c> leaves one, straight in the database.</summary>
    private async Task MuteByHandAsync(FakeUser user, bool expired, ulong? roleId = null, GuildId? guildId = null,
        bool giveRole = true)
    {
        var role = roleId ?? this._muteRoleId;
        var now = DateTimeOffset.UtcNow;
        var mute = SettingsRows.Mute(new UserId(user.Id), guildId ?? GuildId, new ModeratorId(Guild.Moderator.Id),
            new SinId((long)user.Id), now.AddMinutes(-10), expired ? now.AddMinutes(-1) : now.AddMinutes(10),
            new RoleId(role));
        await using (var settingsContext = database.CreateSettingsDbContext())
        {
            settingsContext.Mutes.Add(mute);
            await settingsContext.SaveChangesAsync(Token);
        }

        if (giveRole)
            this._bot.SetRolesByHand(user, [.. Guild.GetMember(user).RoleIds, role]);
        await this._bot.SettleAsync();
    }

    /// <summary>The member's mute row, with its retry columns.</summary>
    private async Task<(string State, int Attempts, string? LastFailure, DateTimeOffset? NextAttemptAt)> StateAsync(
        FakeUser user)
    {
        await using var settingsContext = database.CreateSettingsDbContext();
        var row = await settingsContext.Mutes.AsNoTracking()
            .SingleAsync(mute => mute.UserId == new UserId(user.Id), Token);
        return (row.State, row.Attempts, row.LastFailure, row.NextAttemptAt);
    }

    private Func<RecordedRequest, bool> IsRoleRevoke(FakeUser user)
        => request => request.Method == HttpMethod.Delete
                      && request.Path.StartsWith($"guilds/{Guild.Id}/members/{user.Id}/roles/",
                          StringComparison.Ordinal);

    private Func<RecordedRequest, bool> IsDmTo(FakeUser user)
        => request => request.Method == HttpMethod.Post && request.Path == $"channels/{user.Id + 1_000}/messages";
}
