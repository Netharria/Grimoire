// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     The spam filter's events (<c>SpamEvents</c>, <c>SpamTrackerModule</c>): escalation, scoring, who is filtered,
///     overrides up the channel tree, notifications, refused mutes, where points live, and the module switches. The
///     cases already in <c>SpamFilterTests</c> are not repeated.
/// </summary>
[Collection("Test collection")]
public sealed class SpamEventsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string SpamReason = "Auto mod: Spam detected.";
    private static readonly TimeSpan _handlersSettle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _betweenMessages = TimeSpan.FromMilliseconds(50);

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId OwnerId => new(this.Guild.Owner.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartBotAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Each spam mute in the last day doubles the next, 1 then 2 then 4 minutes. Between bursts the
    ///     mute is lifted and the role taken off, as the expiry task would.
    /// </summary>
    [Fact]
    public async Task RepeatedSpam_DoublesTheMuteEachTime()
    {
        foreach (var minutes in new[] { 1, 2, 4 })
        {
            var started = DateTimeOffset.UtcNow;
            await this.SpamAsync(this.Guild.User1, this.Guild.General);

            var embed = await this.WaitForSpamMuteLogAsync(minutes);
            Field(embed, "Reason").ShouldBe(SpamReason);
            var mute = await this.ActiveMuteAsync(this.Guild.User1);
            (mute.EndTime - started).ShouldBeInRange(TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(10));

            await this.LiftMuteAsync(this.Guild.User1);
        }

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.CountAsync(sin => sin.SinType == SinType.Mute, TestContext.Current.CancellationToken)).ShouldBe(3);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A manual mute from an hour ago counts toward the escalation.</summary>
    [Fact]
    public async Task AManualMuteEarlierToday_DoublesTheSpamMute()
    {
        await this.SeedMuteSinAsync(new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id)), DateTimeOffset.UtcNow.AddHours(-1));

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        await this.WaitForSpamMuteLogAsync(2);
    }

    /// <summary>A pardoned spam mute doesn't count toward the escalation.</summary>
    [Fact]
    public async Task APardonedSpamMute_DoesNotDoubleTheNext()
    {
        var sin = await this.SeedMuteSinAsync(new ModerationActor.System(), DateTimeOffset.UtcNow.AddMinutes(-30));
        await using (var seed = database.CreateDbContext())
        {
            seed.Pardons.Add(new Pardon
            {
                SinId = sin.Id,
                ModeratorId = new ModeratorId(this.Guild.Admin.Id),
                SetAt = DateTimeOffset.UtcNow.AddMinutes(-20)
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        await this.WaitForSpamMuteLogAsync(1);
    }

    /// <summary>A mute older than a day doesn't count, so the next spam mute is back to one minute.</summary>
    [Fact]
    public async Task AMuteOlderThanADay_DoesNotCount()
    {
        await this.SeedMuteSinAsync(new ModerationActor.System(), DateTimeOffset.UtcNow.AddHours(-25));

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        await this.WaitForSpamMuteLogAsync(1);
    }

    /// <summary>
    ///     A muted member who can still post somewhere (a leaky channel) gets no second mute, and the first stays in
    ///     force. The spam is deleted, and the mod log told the mute role leaks there.
    /// </summary>
    [Fact]
    public async Task SpamWhileStillMuted_IsDeleted_AndTheModLogToldTheMuteLeaks()
    {
        await this.SpamAsync(this.Guild.User1, this.Guild.General);
        await this.WaitForSpamMuteLogAsync(1);

        await this.SpamAsync(this.Guild.User1, this.Guild.Announcements);
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>() is { } description
                                                     && description.Contains("but the mute role doesn't stop them posting there",
                                                         StringComparison.Ordinal)
                                                     && description.Contains(this.Guild.Announcements.Mention, StringComparison.Ordinal));
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path.StartsWith($"channels/{this.Guild.Announcements.Id}/messages/",
                                                                StringComparison.Ordinal));

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.SingleAsync(TestContext.Current.CancellationToken)).State.ShouldBe("Active");
    }

    /// <summary>Three different messages that each mention six members, about 25 points each, trip on the third.</summary>
    [Fact]
    public async Task MessagesFullOfMentions_AreSpamOnTheThird()
    {
        FakeUser[] mentioned = [this.Guild.Owner, this.Guild.Moderator, this.Guild.Admin, this.Guild.Higher, this.Guild.OtherBot, this.Guild.Bot];
        var mentions = string.Join(' ', mentioned.Select(user => user.Mention));
        var ids = new List<ulong>();
        foreach (var text in new[] { "look at this", "and this one", "seriously everyone" })
        {
            ids.Add(this._bot.SendMessageMentioning(this.Guild.User1, this.Guild.General, $"{text} {mentions}", mentioned));
            await Task.Delay(_betweenMessages, TestContext.Current.CancellationToken);
        }

        await this.ShouldBeSpamAtAsync(ids, 2);
    }

    /// <summary>Six one-word messages are exactly 60 points, which is not over the threshold. The seventh is.</summary>
    [Fact]
    public async Task SevenQuickOneWordMessages_AreSpamOnTheSeventh()
    {
        var ids = new List<ulong>();
        foreach (var word in new[] { "a", "b", "c", "d", "e", "f", "g" })
        {
            ids.Add(this._bot.SendMessage(this.Guild.User1, this.Guild.General, word));
            await Task.Delay(_betweenMessages, TestContext.Current.CancellationToken);
        }

        await this.ShouldBeSpamAtAsync(ids, 6);
    }

    /// <summary>A 40-line message is about 39 points, and repeating it at once is spam.</summary>
    [Fact]
    public async Task ALongMessageRepeated_IsSpamOnTheSecondCopy()
    {
        var text = string.Join('\n', Enumerable.Range(1, 40).Select(line => $"line {line}"));
        var first = this._bot.SendMessage(this.Guild.User1, this.Guild.General, text);
        await Task.Delay(_betweenMessages, TestContext.Current.CancellationToken);
        var second = this._bot.SendMessage(this.Guild.User1, this.Guild.General, text);

        await this.ShouldBeSpamAtAsync([first, second], 1);
    }

    /// <summary>
    ///     Only Manage Channels or ownership exempts. <c>mod</c> (Manage Messages) and <c>higher</c> (ranked above the
    ///     bot) are muted like anyone.
    /// </summary>
    [Theory]
    [InlineData("mod")]
    [InlineData("higher")]
    public async Task MembersWithoutManageChannels_AreFiltered(string who)
    {
        var member = who == "mod" ? this.Guild.Moderator : this.Guild.Higher;

        await this.SpamAsync(member, this.Guild.General);

        await this.WaitForSpamMuteLogAsync(1);
        this.Guild.GetMember(member).RoleIds.ShouldContain(this._muteRoleId);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.SingleAsync(TestContext.Current.CancellationToken)).UserId.ShouldBe(new UserId(member.Id));
    }

    /// <summary>A voice channel's text chat is filtered like any channel.</summary>
    [Fact]
    public async Task SpamInAVoiceChannelsChat_IsFiltered()
    {
        await this.SpamAsync(this.Guild.User1, this.Guild.Voice);

        await this.WaitForSpamMuteLogAsync(1);
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path.StartsWith($"channels/{this.Guild.Voice.Id}/messages/", StringComparison.Ordinal));
    }

    /// <summary>
    ///     The walk goes thread, channel, category. The first Always filters, the first Never stops
    ///     filtering, and Inherit (or nothing) moves up.
    /// </summary>
    [Theory]
    [InlineData("SPAM-20", "Never", null, null, false)]
    [InlineData("SPAM-21", "Never", "Always", null, true)]
    [InlineData("SPAM-22", "Never", "Inherit", null, false)]
    [InlineData("SPAM-23", null, "Never", "Always", true)]
    public async Task Overrides_AreInheritedFromTheNearestSetting(string caseId, string? category, string? channel, string? thread,
        bool filtered)
    {
        await this.RestartWithGeneralInTheCategoryAsync();
        await this.OverrideAsync(this.Guild.Category, category);
        await this.OverrideAsync(this.Guild.General, channel);
        await this.OverrideAsync(this.Guild.PublicThread, thread);

        await this.SpamAsync(this.Guild.User1, thread is null ? this.Guild.General : this.Guild.PublicThread);

        if (filtered)
            await this.WaitForSpamMuteLogAsync(1);
        else
            await this.ShouldNotBeFilteredAsync();
        this._bot.Logs.Errors.ShouldBeEmpty(caseId);
    }

    /// <summary>
    ///     With DMs closed the member is still muted, and the mod log's embed says the DM failed in its Notified field,
    ///     as for /Mute.
    /// </summary>
    [Fact]
    public async Task SpamFromAMemberWithClosedDms_IsStillMuted_AndTheModLogTold()
    {
        this._bot.Rest.On(HttpMethod.Post, $"channels/{this.Guild.User1.Id + 1_000}/messages",
            _ => FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50007, "Cannot send messages to this user"));

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        var embed = await this.WaitForSpamMuteLogAsync(1);
        Field(embed, "Notified").ShouldBe("No: their DMs are closed");
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this._muteRoleId);
        await this.ActiveMuteAsync(this.Guild.User1);
    }

    /// <summary>
    ///     When the bot can't give the mute role (no Manage Roles, the role above the bot, or the role deleted while
    ///     Moderation was off, so the setting still names it), nothing is recorded and the mod log is told why. The role is granted before the sin and the mute are saved, so the
    ///     expiry task never "unmutes" a member who was never muted.
    /// </summary>
    [Theory]
    [InlineData("SPAM-27 no Manage Roles")]
    [InlineData("SPAM-28 role above the bot")]
    [InlineData("SPAM-29 role deleted")]
    public async Task WhenTheMuteRoleCannotBeGiven_NothingIsRecorded(string situation)
    {
        if (situation.StartsWith("SPAM-27", StringComparison.Ordinal))
            await this.RestartAsync(guild => guild.BotPermissions = FakeGuild.ManageMessagesPermission | FakeGuild.ViewChannelPermission
                                                                    | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        else if (situation.StartsWith("SPAM-28", StringComparison.Ordinal))
            await this.UseMuteRoleAsync(this._bot.Rest.CreateRole("Muted above", position: FakeGuild.RoleAboveTheBot));
        else
        {
            await this._bot.SetModuleAsync(Module.Moderation, false);
            this._bot.Rest.DeleteRole(this._muteRoleId);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            await this._bot.SetModuleAsync(Module.Moderation, true);
        }

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        var notice = await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() is { } description && description.Contains("nobody was muted", StringComparison.Ordinal));
        notice["author"]!["name"]!.GetValue<string>().ShouldBe("Setup problem", situation);
        await Task.Delay(_handlersSettle, TestContext.Current.CancellationToken);
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse(situation);
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse(situation);
    }

    /// <summary>
    ///     Points are kept per guild. Five quick messages in each of two guilds are 50 points in each, not 100
    ///     in one. The second guild is set up to mute, so spam there would show.
    /// </summary>
    [Fact]
    public async Task Points_AreKeptPerGuild()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this.ConfigureSpamFilterAsync(this.Guild);
        var second = this._bot.SecondGuild!;
        await this.ConfigureSpamFilterAsync(second);

        await this.SendDifferentMessagesAsync(this.Guild.General, "one", "two", "three", "four", "five");
        await this.SendDifferentMessagesAsync(second.General, "six", "seven", "eight", "nine", "ten");

        await this.ShouldNotBeFilteredAsync();
    }

    /// <summary>
    ///     Points live in memory, so a restart forgets them. Five quick messages before and five after are not
    ///     spam, though ten in a row would be.
    /// </summary>
    [Fact]
    public async Task Points_AreForgottenOnRestart()
    {
        await this.SendDifferentMessagesAsync(this.Guild.General, "one", "two", "three", "four", "five");
        await Task.Delay(_handlersSettle, TestContext.Current.CancellationToken);

        await this.RestartAsync();
        await this.SendDifferentMessagesAsync(this.Guild.General, "six", "seven", "eight", "nine", "ten");

        await this.ShouldNotBeFilteredAsync();
    }

    /// <summary>
    ///     AntiSpam on and Moderation off, with a mute role set. Nobody is muted, but the
    ///     spam is deleted and the mod log, in the General module, says why.
    /// </summary>
    [Fact]
    public async Task WithModerationOff_SpamIsDeleted_AndTheModLogSaysWhy()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        await this.SpamAsync(this.Guild.User1, this.Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
            == $"Deleted spam from {this.Guild.User1.Mention} in {this.Guild.General.Mention}. Nobody was muted: the "
            + "Moderation module is off.");
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path.StartsWith($"channels/{this.Guild.General.Id}/messages/",
                                                                StringComparison.Ordinal));
        await this.ShouldNotBeFilteredAsync();
    }

    private async Task StartBotAsync(Action<FakeGuild>? configureGuild = null)
    {
        this._bot = await GrimoireTestBot.StartAsync(database, configureGuild);
        await this.ConfigureSpamFilterAsync(this.Guild);
    }

    /// <summary>A restart keeps the database. The new fake guild hands out the same id for the recreated mute role.</summary>
    private async Task RestartAsync(Action<FakeGuild>? configureGuild = null)
    {
        await this._bot.DisposeAsync();
        await this.StartBotAsync(configureGuild);
    }

    private Task RestartWithGeneralInTheCategoryAsync()
        => this.RestartAsync(guild => guild.SetParent(guild.General, guild.Category));

    /// <summary>Moderation on with the mod log, AntiSpam on, and a Muted role the bot can give.</summary>
    private async Task ConfigureSpamFilterAsync(FakeGuild guild)
    {
        await this._bot.ConfigureModerationAsync(guild);
        await this._bot.SetModuleAsync(Module.AntiSpam, true, guild);
        var roleId = guild.AddRole("Muted");
        this._bot.Gateway.Dispatch("GUILD_ROLE_CREATE", new JsonObject
        {
            ["guild_id"] = FakeUser.Snowflake(guild.Id), ["role"] = guild.RoleJsonOf(roleId)!.DeepClone()
        });
        (await this.Settings.SetMuteRole(new GuildId(guild.Id), new ModeratorId(guild.Owner.Id), new RoleId(roleId))).ShouldBeSetOrUnchanged();
        if (guild == this.Guild)
            this._muteRoleId = roleId;
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    }

    private async Task UseMuteRoleAsync(ulong roleId)
    {
        (await this.Settings.SetMuteRole(this.GuildId, this.OwnerId, new RoleId(roleId))).ShouldBeSaved();
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    }

    private async Task OverrideAsync(FakeChannel channel, string? option)
    {
        if (option is null)
            return;
        var setting = option switch
        {
            "Always" => SpamFilterOverrideOption.AlwaysFilter,
            "Never" => SpamFilterOverrideOption.NeverFilter,
            _ => Option<SpamFilterOverrideOption>.None
        };
        (await this.Settings.SetSpamFilterOverrideAsync(new ChannelId(channel.Id), this.GuildId, this.OwnerId, setting,
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
    }

    /// <summary>
    ///     Four identical messages in a row: about 10, 30, 50 and 70 points, so the fourth (or, straight after an earlier
    ///     burst whose text it repeats, the third) trips the filter. The points then reset, so one burst is one mute.
    /// </summary>
    private async Task SpamAsync(FakeUser user, FakeChannel channel)
    {
        for (var i = 0; i < 4; i++)
        {
            this._bot.SendMessage(user, channel, "buy cheap gold now");
            await Task.Delay(_betweenMessages, TestContext.Current.CancellationToken);
        }
    }

    private async Task SendDifferentMessagesAsync(FakeChannel channel, params string[] texts)
    {
        foreach (var text in texts)
        {
            this._bot.SendMessage(this.Guild.User1, channel, text);
            await Task.Delay(_betweenMessages, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Exactly the message at <paramref name="spamIndex" /> tripped the filter: it alone is deleted, with one sin.</summary>
    private async Task ShouldBeSpamAtAsync(IReadOnlyList<ulong> ids, int spamIndex)
    {
        await this.WaitForSpamMuteLogAsync(1);
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path == $"channels/{this.Guild.General.Id}/messages/{ids[spamIndex]}");
        await Task.Delay(_handlersSettle, TestContext.Current.CancellationToken);
        this._bot.Rest.Requests.Where(request => request.Method == HttpMethod.Delete && request.Path.Contains("/messages/", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    private Task<JsonNode> WaitForSpamMuteLogAsync(int minutes)
        => this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Mute"
                                                  && Field(e, "Length") == (minutes == 1 ? "1 Minute" : $"{minutes} Minutes"));

    private static string? Field(JsonNode embed, string name)
        => embed["fields"]?.AsArray().FirstOrDefault(field => field?["name"]?.GetValue<string>() == name)?["value"]?.GetValue<string>();

    private async Task<Mute> ActiveMuteAsync(FakeUser user)
        => await GrimoireTestBot.EventuallyAsync(
            async () => (await this._bot.MuteInForceAsync(this.GuildId, new UserId(user.Id))).Match(mute => mute, () => null!),
            mute => mute is not null) ?? throw new ShouldAssertException($"{user.Username} has no active mute");

    /// <summary>Ends the mute as the expiry task would: the mute is recorded as removed and the role comes off.</summary>
    private async Task LiftMuteAsync(FakeUser user)
    {
        await this.ActiveMuteAsync(user);
        await this._bot.EndMuteAsync(this.GuildId, new UserId(user.Id), new ModeratorId(this.Guild.Bot.Id));
        this._bot.SetRolesByHand(user, [.. this.Guild.GetMember(user).RoleIds.Where(role => role != this._muteRoleId)]);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
    }

    private async Task<Sin> SeedMuteSinAsync(ModerationActor actor, DateTimeOffset at)
    {
        var sin = SinRows.Mute(actor, new UserId(this.Guild.User1.Id), this.GuildId, at);
        await using var dbContext = database.CreateDbContext();
        dbContext.Sins.Add(sin);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return sin;
    }

    private async Task ShouldNotBeFilteredAsync()
    {
        await Task.Delay(_handlersSettle, TestContext.Current.CancellationToken);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        this._bot.Rest.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put && request.Path.Contains("/roles/", StringComparison.Ordinal));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }
}
