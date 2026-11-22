// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Services;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Lock</c> and <c>/Unlock</c> through the real host (spec 3.5): the C7 smoke tests, the live Discord
///     operations, the registration and the text forms. The rules are unit-tested (<c>LockChannelTests</c>,
///     <c>LockPermissionsTests</c>, <c>UnlockChannelTests</c>). A channel lock edits the <c>@everyone</c> overwrite,
///     whose id is the guild's. Thread enforcement is in <c>ThreadLockTests</c>, expiry in <c>LockExpiryTests</c>.
/// </summary>
[Collection("Test collection")]
public sealed class LockCommandTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong AttachFiles = 1UL << 15;
    private const ulong EmbedLinks = 1UL << 14;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong TextLock = SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;

    /// <summary>What a lock denies on voice and stage channels: voice, and their text chat, which has no threads.</summary>
    private const ulong VoiceLock = Connect | Speak | SendMessages | SendTtsMessages | AddReactions;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    // ── /Lock ─────────────────────────────────────────────────────────────────

    /// <summary>MOD-144, the C7 smoke test: the lock bits denied to @everyone, an Active lock, the reply and the log.</summary>
    [Fact]
    public async Task Lock_DeniesTheLockPermissions_RecordsAndLogsIt()
    {
        var reply = (await this.LockAsync(this.Guild.General, "2m")).Embed!;

        Author(reply).ShouldBe("Lock");
        (Field(reply, "Channel"), Field(reply, "Length")).ShouldBe((this.Guild.General.Mention, "2 Minutes"));
        FieldNames(reply).ShouldNotContain("Status");
        this.EveryoneOverwrite(this.Guild.General).ShouldBe((0UL, TextLock));
        var channelLock = (await this.InForceAsync(this.Guild.General)).ShouldBeSome();
        channelLock.State.ShouldBeOfType<ItemState.Active>();
        // The set time is the invocation's (its snowflake's), so the end is two minutes after it (Q31).
        channelLock.EndTime.ShouldBe(channelLock.SetAt.AddMinutes(2));
        (channelLock.PreviouslyAllowed.Permissions, channelLock.PreviouslyDenied.Permissions).ShouldBe((0L, 0L));
        await this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == "Lock");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>MOD-148, MOD-149 and MOD-153: unlock restores the lock bits exactly and leaves everything else alone.</summary>
    [Fact]
    public async Task Unlock_RestoresThePreLockState_AndKeepsLaterUnrelatedChanges()
    {
        await this.SetEveryoneOverwriteAsync(this.Guild.General, SendMessages, AddReactions);
        await this.LockAsync(this.Guild.General, "2m");
        var (allowed, denied) = this.EveryoneOverwrite(this.Guild.General)!.Value;
        await this.SetEveryoneOverwriteAsync(this.Guild.General, allowed, denied | EmbedLinks);

        Author((await this.UnlockAsync(this.Guild.General, "all clear")).Embed!).ShouldBe("Unlock");

        this.EveryoneOverwrite(this.Guild.General).ShouldBe((SendMessages, AddReactions | EmbedLinks));
        await using var settingsContext = database.CreateSettingsDbContext();
        var removed = (await settingsContext.ChannelLocks.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
            .ShouldHaveSingleItem().ToLock();
        removed.State.ShouldBeOfType<ItemState.Removed>().Reason!.Value.Value.ShouldBe("all clear");
        await this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == "Unlock");
    }

    /// <summary>MOD-151 and MOD-152: locking again keeps the original pre-lock state, so unlock restores that.</summary>
    [Fact]
    public async Task LockingTwice_KeepsTheOriginalState_ForTheUnlock()
    {
        await this.SetEveryoneOverwriteAsync(this.Guild.General, SendMessages, AttachFiles);
        await this.LockAsync(this.Guild.General, "2m");

        Field((await this.LockAsync(this.Guild.General, "1h")).Embed!, "Length").ShouldBe("1 Hour");
        (await this.InForceAsync(this.Guild.General)).ShouldBeSome().PreviouslyAllowed.Permissions
            .ShouldBe((long)SendMessages);

        await this.UnlockAsync(this.Guild.General);
        this.EveryoneOverwrite(this.Guild.General).ShouldBe((SendMessages, AttachFiles));
    }

    /// <summary>
    ///     MOD-154 and MOD-155: categories and forums are locked the same way. A category's overwrite reaches the voice
    ///     channels synced to it too, so it also denies the voice set.
    /// </summary>
    [Theory]
    [InlineData("category")]
    [InlineData("forum")]
    public async Task Lock_WorksOnCategoriesAndForums(string kind)
    {
        var channel = kind == "category" ? this.Guild.Category : this.Guild.Forum;

        await this.LockAsync(this.Guild.General, "2m", channel);

        this.EveryoneOverwrite(channel).ShouldBe((0UL, kind == "category" ? TextLock | VoiceLock : TextLock));
        (await this.InForceAsync(channel)).IsSome.ShouldBeTrue();
    }

    /// <summary>Unlocking a category puts both its text and its voice bits back.</summary>
    [Fact]
    public async Task Unlock_OfACategory_RestoresItsTextAndVoiceBits()
    {
        await this.SetEveryoneOverwriteAsync(this.Guild.Category, SendMessages | Connect, AttachFiles);
        await this.LockAsync(this.Guild.General, "2m", this.Guild.Category);

        await this.UnlockAsync(this.Guild.Category);
        this.EveryoneOverwrite(this.Guild.Category).ShouldBe((SendMessages | Connect, AttachFiles));
    }

    /// <summary>MOD-156: the voice set, through the live overwrite.</summary>
    [Fact]
    public async Task Lock_OfAVoiceChannel_DeniesTheVoiceSet()
    {
        await this.LockAsync(this.Guild.General, "2m", this.Guild.Voice);

        this.EveryoneOverwrite(this.Guild.Voice).ShouldBe((0UL, VoiceLock));
    }

    /// <summary>M-8: a thread lock deletes what's posted, so the bot needs Manage Messages there; refused before recording.</summary>
    [Fact]
    public async Task Lock_OfAThread_WithoutManageMessages_IsRefused()
    {
        await this.RestartBotWithAsync(FakeGuild.ManageChannelsPermission | FakeGuild.ManageRolesPermission);

        var reply = await this.LockAsync(this.Guild.General, "2m", this.Guild.PublicThread);

        reply.Description!.ShouldStartWith(
            $"I can't lock or unlock {this.Guild.PublicThread.Mention}: I need **Manage Messages** there.");
        reply.IsEphemeral.ShouldBeTrue();
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.ThreadLocks.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    /// <summary>M-4: Discord checks the moderator only where the command is run, so the core checks the target.</summary>
    [Fact]
    public async Task Lock_OfAChannelTheModeratorCantManage_IsRefused()
    {
        await this.DenyModeratorManageMessagesAsync(this.Guild.ModLog);

        (await this.LockAsync(this.Guild.General, "2m", this.Guild.ModLog)).Description
            .ShouldBe($"You need **Manage Messages** in {this.Guild.ModLog.Mention} to lock or unlock it.");

        this.EveryoneOverwrite(this.Guild.ModLog).ShouldBeNull();
        (await this.InForceAsync(this.Guild.ModLog)).IsNone.ShouldBeTrue();
    }

    /// <summary>
    ///     MOD-173 and MOD-174: a channel the bot can't see is refused before anything is recorded or sent (OQ-6), with
    ///     the missing permission named.
    /// </summary>
    [Fact]
    public async Task Lock_OfAChannelTheBotCantSee_IsRefusedBeforeAnythingIsRecorded()
    {
        await this.RestartBotWithAsync(FakeGuild.ManageChannelsPermission | FakeGuild.ManageRolesPermission);

        (await this.LockAsync(this.Guild.General, "2m", this.Guild.Private)).Description!
            .ShouldStartWith($"I can't lock or unlock {this.Guild.Private.Mention}: I need **View Channel** there.");

        (await this.InForceAsync(this.Guild.Private)).IsNone.ShouldBeTrue();
        this._bot.Rest.Requests.ShouldNotContain(request => request.Path.Contains("/permissions/"));
    }

    /// <summary>
    ///     OQ-6: the bot can only deny what it holds, so a voice lock without Connect is refused, naming it; after
    ///     <c>/Mutes Refresh</c> gives the bot its Manage Roles overwrite there (spec 3.5, section 2.7), it works.
    /// </summary>
    [Fact]
    public async Task Lock_OfAVoiceChannel_WithoutConnect_IsRefused_UntilMutesRefresh()
    {
        await this.RestartBotWithAsync(FakeGuild.ManageChannelsPermission | FakeGuild.ManageRolesPermission
                                       | AddReactions | SendTtsMessages | SendMessagesInThreads);

        (await this.LockAsync(this.Guild.General, "2m", this.Guild.Voice)).Description!
            .ShouldStartWith($"I can't lock or unlock {this.Guild.Voice.Mention}: I need **Connect** there.");

        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetMuteRole(new GuildId(this.Guild.Id),
            new ModeratorId(this.Guild.Owner.Id), new RoleId(muteRoleId),
            cancellationToken: TestContext.Current.CancellationToken)).ShouldBeSaved();
        await this._bot.RunSlashCommandAndWaitAsync(this.Guild.General, "mutes", this.Guild.Owner,
            SlashOption.Subcommand("refresh"));
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path == $"channels/{this.Guild.Voice.Id}/permissions/{this.Guild.Bot.Id}");
        this.Guild.OverwriteOf(this.Guild.Voice.Id, this.Guild.Bot.Id)!.Value.Allow
            .ShouldBe((ulong)LockPermissions.ToBits(BotOverwrite.Allows));

        Author((await this.LockAsync(this.Guild.General, "2m", this.Guild.Voice)).Embed!).ShouldBe("Lock");
        this.EveryoneOverwrite(this.Guild.Voice).ShouldBe((0UL, VoiceLock));
    }

    /// <summary>
    ///     MOD-173: a permission removed after the checks: Discord refuses the overwrite. The lock is recorded Pending,
    ///     the reply says it's queued, and the processor retries (spec 3.5, section 2.1).
    /// </summary>
    [Fact]
    public async Task Lock_ThatDiscordRefusesAnyway_IsQueued()
    {
        this._bot.Rest.On(HttpMethod.Put, $"channels/{this.Guild.General.Id}/permissions/{this.Guild.Id}",
            _ => FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions"));

        var reply = (await this.LockAsync(this.Guild.General, "2m")).Embed!;

        Field(reply, "Status").ShouldBe(
            "Queued: I'm not allowed to change this channel's permissions. I'll keep trying until the lock ends.");
        (await this.InForceAsync(this.Guild.General)).ShouldBeSome().State.ShouldBeOfType<ItemState.Pending>();
    }

    /// <summary>The registration: one length box with suggestions, Discord's channel picker, the reason.</summary>
    /// <remarks>Cases: MOD-157, MOD-158 and MOD-169 (the length is now checked by validation, not Discord).</remarks>
    [Fact]
    public void LockAndUnlock_AreRegisteredWithTheirOptions()
    {
        var lockCommand = this._bot.Rest.RegisteredCommands["lock"];
        var options = lockCommand["options"]!.AsArray();
        options.Select(o => o!["name"]!.GetValue<string>()).ShouldBe(["duration", "channel", "reason"]);
        var duration = options.Single(o => o!["name"]!.GetValue<string>() == "duration")!;
        (duration["type"]!.GetValue<int>(), duration["autocomplete"]!.GetValue<bool>(),
            duration["required"]!.GetValue<bool>()).ShouldBe((3, true, true));
        var channel = options.Single(o => o!["name"]!.GetValue<string>() == "channel")!;
        channel["type"]!.GetValue<int>().ShouldBe(7);
        (channel["autocomplete"]?.GetValue<bool>() ?? false).ShouldBeFalse();
        channel["channel_types"]!.AsArray().Select(type => type!.GetValue<int>())
            .ShouldBe([0, 11, 12, 4, 15, 2, 13], ignoreOrder: true);
        var unlock = this._bot.Rest.RegisteredCommands["unlock"];
        unlock["options"]!.AsArray().Select(o => o!["name"]!.GetValue<string>()).ShouldBe(["channel", "reason"]);
        var manageMessages = FakeGuild.ManageMessagesPermission.ToString(CultureInfo.InvariantCulture);
        lockCommand["default_member_permissions"]!.ToString().ShouldBe(manageMessages);
        unlock["default_member_permissions"]!.ToString().ShouldBe(manageMessages);
    }

    /// <summary>The length box suggests lengths, as <c>/Mute</c>'s does.</summary>
    [Fact]
    public async Task TheDurationBox_SuggestsLengths()
    {
        var choices = await this._bot.RunAutocompleteAndWaitAsync("lock", this.Guild.Moderator, "duration",
            SlashOption.String("duration", "5"));

        choices.ShouldBe([new FakeChoice("5 Minutes", "5m"), new FakeChoice("5 Hours", "5h"), new FakeChoice("5 Days", "5d")]);
    }

    /// <summary>MOD-171: owner and Administrator can lock; Discord gates everyone else on Manage Messages.</summary>
    [Theory]
    [InlineData("owner")]
    [InlineData("admin")]
    public async Task Lock_ByTheOwnerOrAnAdmin_Works(string who)
    {
        var user = who == "owner" ? this.Guild.Owner : this.Guild.Admin;

        Author((await this._bot.RunSlashCommandAndWaitAsync(this.Guild.General, "lock", user,
            SlashOption.String("duration", "2m"))).Embed!).ShouldBe("Lock");
    }

    /// <summary>MOD-172: DSharpPlus's gate, for both commands.</summary>
    [Theory]
    [InlineData("lock")]
    [InlineData("unlock")]
    public async Task WhenTheBotLacksManageChannels_IsRefused(string command)
    {
        await this.RestartBotWithAsync(FakeGuild.ManageRolesPermission);

        var reply = command == "lock"
            ? await this.LockAsync(this.Guild.General, "2m")
            : await this.UnlockAsync(this.Guild.General);

        reply.Description.ShouldBe("The bot did not have the needed permissions to execute this command.");
        this.EveryoneOverwrite(this.Guild.General).ShouldBeNull();
    }

    /// <summary>MOD-177 and KI-102: overwrites need Manage Roles, so both commands are stopped by the gate.</summary>
    [Theory]
    [InlineData("lock")]
    [InlineData("unlock")]
    public async Task WithoutManageRoles_IsRefused(string command)
    {
        await this.RestartBotWithAsync(FakeGuild.ManageChannelsPermission);

        var reply = command == "lock"
            ? await this.LockAsync(this.Guild.General, "2m")
            : await this.UnlockAsync(this.Guild.General);

        reply.Description.ShouldBe("The bot did not have the needed permissions to execute this command.");
        this.EveryoneOverwrite(this.Guild.General).ShouldBeNull();
    }

    // ── Threads ───────────────────────────────────────────────────────────────

    /// <summary>MOD-159, MOD-163 and MOD-164, the C7 smoke test for a thread: Active at once, then Removed.</summary>
    [Fact]
    public async Task ThreadLockAndUnlock_ReplyAndRecord()
    {
        var thread = this.Guild.PublicThread;

        Field((await this.LockAsync(this.Guild.General, "2m", thread)).Embed!, "Channel").ShouldBe(thread.Mention);
        await using (var settingsContext = database.CreateSettingsDbContext())
            (await settingsContext.ThreadLocks.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken))
                .State.ShouldBe(nameof(ItemState.Active));

        Author((await this.UnlockAsync(thread)).Embed!).ShouldBe("Unlock");
        var again = await this.UnlockAsync(thread);
        (again.Description, again.IsEphemeral).ShouldBe(($"{thread.Mention} is not locked.", true));
    }

    // ── Text (C11, KI-117; target first, owner 2026-11-21) ────────────────────

    /// <summary>Section 2.1.1's text forms: the target only as the first word, and only by its shape.</summary>
    [Theory]
    [InlineData("{general} 2h raid", "general", "raid", "2 Hours")]
    [InlineData("2h raid in progress", "here", "raid in progress", "2 Hours")]
    [InlineData("{generalLink} 2 hours raid", "general", "raid", "2 Hours")]
    [InlineData("{generalId} 30m", "general", null, "30 Minutes")]
    [InlineData("2h", "here", null, "2 Hours")]
    [InlineData("2h {general} raid", "here", "{general} raid", "2 Hours")]
    [InlineData("1h general bad behaviour", "here", "general bad behaviour", "1 Hour")]
    public async Task Lock_AsText_ReadsTheTargetFirst_AndKeepsTheWholeReason(string arguments, string target,
        string? reason, string length)
    {
        var here = this.Guild.LevelLog;

        var embed = await this.TextAsync(here, $"!lock {this.Expand(arguments)}");

        Author(embed).ShouldBe("Lock", embed.ToJsonString());
        Field(embed, "Channel").ShouldBe(target == "here" ? here.Mention : this.Guild.General.Mention);
        Field(embed, "Length").ShouldBe(length);
        if (reason is null)
            FieldNames(embed).ShouldNotContain("Reason");
        else
            Field(embed, "Reason").ShouldBe(this.Expand(reason));
    }

    [Fact]
    public async Task Lock_AsText_WithAChannelButNoLength_SaysHowToWriteIt()
    {
        var embed = await this.TextAsync(this.Guild.LevelLog, $"!lock {this.Guild.General.Mention}");

        embed["description"]!.GetValue<string>().ShouldBe(ModerationDuration.FormatMessage);
        (await this.InForceAsync(this.Guild.General)).IsNone.ShouldBeTrue();
    }

    /// <summary>An id that isn't a channel of this server is refused, and nothing is recorded.</summary>
    [Fact]
    public async Task Lock_AsText_OfAnotherServersChannel_IsRefused()
    {
        var embed = await this.TextAsync(this.Guild.LevelLog, "!lock 1234567890123456789 2h");

        embed["description"]!.GetValue<string>().ShouldBe("I can't find <#1234567890123456789> in this server.");
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.ChannelLocks.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("{general} all clear", "general", "all clear")]
    [InlineData("all clear", "here", "all clear")]
    public async Task Unlock_AsText_ReadsTheTargetFirst(string arguments, string target, string reason)
    {
        await this.LockAsync(this.Guild.General, "1h");
        await this.LockAsync(this.Guild.General, "1h", this.Guild.LevelLog);

        var embed = await this.TextAsync(this.Guild.LevelLog, $"!unlock {this.Expand(arguments)}");

        Author(embed).ShouldBe("Unlock", embed.ToJsonString());
        Field(embed, "Channel").ShouldBe(target == "here" ? this.Guild.LevelLog.Mention : this.Guild.General.Mention);
        Field(embed, "Reason").ShouldBe(reason);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string Expand(string text) => text
        .Replace("{generalLink}", $"https://discord.com/channels/{this.Guild.Id}/{this.Guild.General.Id}",
            StringComparison.Ordinal)
        .Replace("{generalId}", this.Guild.General.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{general}", this.Guild.General.Mention, StringComparison.Ordinal);

    /// <summary>A text command's public reply (C11): the bot's first embed post in that channel.</summary>
    private async Task<JsonNode> TextAsync(FakeChannel channel, string content)
    {
        this._bot.SendMessage(this.Guild.Moderator, channel, content);
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{channel.Id}/messages"
                                              && request.Json?["embeds"]?[0] is not null);
        return post.Json!["embeds"]![0]!;
    }

    private async Task RestartBotWithAsync(ulong extraBotPermissions)
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission
            | extraBotPermissions);
        await this._bot.ConfigureModerationAsync();
    }

    private Task<FakeReply> LockAsync(FakeChannel from, string duration, FakeChannel? channel = null,
        string? reason = null)
        => this._bot.RunSlashCommandAndWaitAsync(from, "lock", this.Guild.Moderator,
        [
            SlashOption.String("duration", duration),
            .. channel is null ? System.Array.Empty<SlashOption>() : [SlashOption.Channel("channel", channel)],
            .. reason is null ? System.Array.Empty<SlashOption>() : [SlashOption.String("reason", reason)]
        ]);

    private Task<FakeReply> UnlockAsync(FakeChannel channel, string? reason = null)
        => this._bot.RunSlashCommandAndWaitAsync(this.Guild.General, "unlock", this.Guild.Moderator,
        [
            SlashOption.Channel("channel", channel),
            .. reason is null ? System.Array.Empty<SlashOption>() : [SlashOption.String("reason", reason)]
        ]);

    private Task<Option<ChannelLock>> InForceAsync(FakeChannel channel)
        => this._bot.RunEffectAsync(Db<GrimoireRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
                LockSql.ChannelInForce(new GuildId(this.Guild.Id), new ChannelId(channel.Id))))
            .ContinueWith(task => task.Result.Map(row => row.ToLock()), TaskScheduler.Default);

    private (ulong Allow, ulong Deny)? EveryoneOverwrite(FakeChannel channel) => this.Guild.OverwriteOf(channel.Id, this.Guild.Id);

    /// <summary>Sets the @everyone overwrite as a moderator would by hand, and lets the bot's cache see it.</summary>
    private async Task SetEveryoneOverwriteAsync(FakeChannel channel, ulong allow, ulong deny)
    {
        this.Guild.SetOverwrite(channel.Id, this.Guild.Id, 0, allow, deny);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(channel));
        await Task.Delay(TimeSpan.FromMilliseconds(150), TestContext.Current.CancellationToken);
    }

    /// <summary>Takes Manage Messages from the moderator role in one channel, as for a moderator of other channels.</summary>
    private async Task DenyModeratorManageMessagesAsync(FakeChannel channel)
    {
        this.Guild.SetOverwrite(channel.Id, this.Guild.ModeratorRoleId, 0, 0, FakeGuild.ManageMessagesPermission);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(channel));
        await Task.Delay(TimeSpan.FromMilliseconds(150), TestContext.Current.CancellationToken);
    }

    private static string Author(JsonNode embed) => embed["author"]?["name"]?.GetValue<string>() ?? string.Empty;

    private static string[] FieldNames(JsonNode embed)
        => [.. (embed["fields"]?.AsArray() ?? []).Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
