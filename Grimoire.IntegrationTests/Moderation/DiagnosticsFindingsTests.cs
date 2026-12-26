// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics Check</c> gates and what the report says on a real guild cache, and what <c>/Mutes Create</c>
///     denies. The analysis on plain snapshots is unit tested in
///     <c>Features/Moderation/Diagnostics/</c>; these tests read the attached report, so the snapshot builder and the
///     cache are covered too.
/// </summary>
/// <remarks>
///     Most tests start from a "muted guild": @everyone may speak, and a <c>Muted</c> role denies the text set on text,
///     forum and media channels and the voice set on voice and stage channels, as <c>/Mutes Create</c> leaves it. So
///     the report has no findings until a test adds one.
/// </remarks>
[Collection(TestCollections.Moderation)]
public sealed class DiagnosticsFindingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    internal const string ReportFile = "server-diagnostics.md";
    internal const string MutesSection = "Mutes may not work";
    internal const string LocksSection = "Locks may not work";

    private const string MuteRoleNotDenied = "The mute role doesn't stop muted members posting";

    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong TextLock =
        SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;
    private const ulong VoiceSpeak = Connect | Speak;

    /// <summary>What the mute role denies on voice and stage channels, which have a text chat but no threads.</summary>
    private const ulong VoiceMute = VoiceSpeak | SendMessages | SendTtsMessages | AddReactions;

    /// <summary>What @everyone holds in a usual server: it can see, type and talk.</summary>
    private const ulong EveryoneCanSpeak = FakeGuild.ViewChannelPermission | TextLock | VoiceSpeak;

    /// <summary>A bot without Administrator, Manage Roles or Manage Channels.</summary>
    private const ulong PlainBot =
        FakeGuild.ViewChannelPermission
        | FakeGuild.SendMessagesPermission
        | FakeGuild.EmbedLinksPermission;

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync() => await database.ResetDatabase();

    public async ValueTask DisposeAsync()
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
    }

    /// <summary>The owner and a member whose only power is Manage Guild may run it.</summary>
    [Fact]
    public async Task Check_IsAllowedForTheOwner_AndAManageGuildMember()
    {
        await this.StartMutedGuildAsync();
        this.Guild.SetRoles(this.Guild.User1, this.Guild.ManagerRoleId);

        foreach (var member in new[] { this.Guild.Owner, this.Guild.User1 })
        {
            var (reply, report) = await this.CheckAsync(member);
            reply.Embed!["title"]!
                .GetValue<string>()
                .ShouldBe("Server diagnostics", member.Username);
            report.ShouldStartWith("# Server diagnostics");
        }
    }

    /// <summary>Discord never offers the command in a DM, so <c>RequireGuild</c> is never reached from one.</summary>
    [Fact]
    public async Task Diagnostics_IsNotOfferedInDirectMessages()
    {
        await this.StartMutedGuildAsync();

        this._bot.Rest.RegisteredCommands["diagnostics"]["dm_permission"]
            ?.GetValue<bool>()
            .ShouldBe(false);
    }

    /// <summary>
    ///     A bot without Manage Roles or Manage Channels still answers, even from a channel it can't send in. Both
    ///     permissions are reported, and the mute role sitting above the bot is not: Manage Roles comes first.
    /// </summary>
    [Fact]
    public async Task Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone()
    {
        await this.StartMutedGuildAsync(
            guild => guild.BotPermissions = PlainBot,
            muteRolePosition: FakeGuild.RoleAboveTheBot
        );

        var (reply, _) = await this.CheckAsync(this.Guild.Admin, this.Guild.Private);

        reply.IsEphemeral.ShouldBeTrue();
        reply
            .Description!.Split('\n')
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
            .ShouldBe([
                "- I don't have Manage Roles, so I can't mute, unmute or lock. *Fix by hand:* in **Server Settings > "
                    + $"Roles**, open **<@&{this.Guild.BotRoleId}>** (my role), then **Permissions**, and turn on "
                    + "**Manage Roles**.",
                "- I don't have Manage Channels, so `/Lock` refuses. *Fix by hand:* in **Server Settings > Roles**, open "
                    + $"**<@&{this.Guild.BotRoleId}>** (my role), then **Permissions**, and turn on **Manage Channels**.",
            ]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Each guild's report covers its own mute role, ignore list and channels.</summary>
    [Fact]
    public async Task Check_InEachGuild_ReportsOnlyThatGuild()
    {
        await this.StartMutedGuildAsync(secondGuild: true);
        var second = this._bot.SecondGuild!;
        await this._bot.ConfigureModerationAsync(second);
        await this._bot.DiagnosticsIgnoreAsync(
            this.Guild.Admin,
            "add",
            [],
            this.Guild.ModeratorRoleId
        );

        var (_, first) = await this.CheckAsync(this.Guild.Admin);
        var (_, other) = await this.CheckAsync(this.Guild.Admin, second.General);

        first.ShouldContain("**Ignored roles:** Moderator");
        first.ShouldNotContain("No mute role is set.");
        other.ShouldContain("No mute role is set.");
        other.ShouldNotContain("Ignored roles");
    }

    /// <summary>Check reads the cache, so an overwrite changed by hand shows once Discord announces it.</summary>
    [Fact]
    public async Task Check_AfterAnOverwriteIsChangedByHand_ReflectsTheChange()
    {
        await this.StartMutedGuildAsync();
        (await this.CheckAsync(this.Guild.Admin)).Report.ShouldNotContain("Moderator");

        this.Guild.SetOverwrite(
            this.Guild.General.Id,
            this.Guild.ModeratorRoleId,
            0,
            SendMessages,
            0
        );
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));

        var report = await GrimoireTestBot.EventuallyAsync(
            async () => (await this.CheckAsync(this.Guild.Admin)).Report,
            text => Findings(text, MutesSection, this.Guild.General).Count > 0
        );
        Findings(report, MutesSection, this.Guild.General)
            .ShouldBe(["Roles can still post while muted: Moderator"]);
    }

    /// <summary>A channel hidden from @everyone, with no other role let in, is named on the admin-only line.</summary>
    [Fact]
    public async Task Check_NamesTheChannelsOnlyAdminsAndBotsCanSee()
    {
        await this.StartMutedGuildAsync();
        this.Guild.SetOverwrite(
            this.Guild.ModLog.Id,
            this.Guild.Id,
            0,
            0,
            FakeGuild.ViewChannelPermission
        );
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.ModLog));

        const string label = "**Only admins and bots can see:** ";
        var report = await GrimoireTestBot.EventuallyAsync(
            async () => (await this.CheckAsync(this.Guild.Admin)).Report,
            text =>
                text.Contains($"#{this.Guild.ModLog.Name}", StringComparison.Ordinal)
                && text.Contains(label, StringComparison.Ordinal)
        );
        var line = report
            .Split('\n')
            .Single(text => text.StartsWith(label, StringComparison.Ordinal));
        line.ShouldContain($"#{this.Guild.ModLog.Name}");
        line.ShouldNotContain($"#{this.Guild.General.Name}");
    }

    /// <summary>
    ///     A role that leaks is listed under its channel with the permissions its own allow grants, and the fix line
    ///     says where to click to clear them.
    /// </summary>
    [Fact]
    public async Task Check_ListsALeakingRolesAllowsUnderItsChannel_WithTheClickPath()
    {
        await this.StartMutedGuildAsync();
        this.Guild.SetOverwrite(
            this.Guild.General.Id,
            this.Guild.ModeratorRoleId,
            0,
            SendMessages,
            0
        );
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));

        var report = await GrimoireTestBot.EventuallyAsync(
            async () => (await this.CheckAsync(this.Guild.Admin)).Report,
            text => Findings(text, MutesSection, this.Guild.General).Count > 0
        );

        report.ShouldContain(
            "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select each role named, "
                + "and set each permission named to neutral (**/**). If a role should keep posting while muted, "
                + "ignore it instead with `/Diagnostics Ignore`.\n\n"
                + $"- #{this.Guild.General.Name}\n  - Moderator\n    - Send Messages\n\n"
        );
    }

    /// <summary>
    ///     Announcement channels and threads are never checked, nor changed by Fix, so none is named. A category gets
    ///     only the bot's checks, which pass here, so the report finds nothing.
    /// </summary>
    [Fact]
    public async Task Check_SkipsAnnouncementChannels_AndThreads_AndCategoriesGetOnlyTheBotChecks()
    {
        await this.StartMutedGuildAsync();

        var (reply, report) = await this.CheckAsync(this.Guild.Admin);

        report.ShouldContain("No problems found.");
        report.ShouldNotContain("may not work");
        foreach (
            var skipped in new[]
            {
                this.Guild.Announcements,
                this.Guild.PublicThread,
                this.Guild.PrivateThread,
                this.Guild.ForumPost,
            }
        )
            report
                .Contains($"#{skipped.Name}", StringComparison.Ordinal)
                .ShouldBeFalse(skipped.Name);
        reply.Description!.ShouldContain("No problems found.");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Forum and media channels use the text set, so both are listed when the mute role isn't denied.</summary>
    [Fact]
    public async Task Check_ListsForumAndMediaChannels_WithoutAMuteOverwrite()
    {
        await this.StartMutedGuildAsync(
            guild => guild.HasMediaChannel = true,
            g => [g.Forum, g.Media]
        );

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, MutesSection, this.Guild.Forum).ShouldBe([MuteRoleNotDenied]);
        Findings(report, MutesSection, this.Guild.Media).ShouldBe([MuteRoleNotDenied]);
    }

    /// <summary>Media channels, which <c>/Lock</c> refuses, get no lock findings. Forums do.</summary>
    [Fact]
    public async Task Check_DoesNotLockCheckMediaChannels()
    {
        await this.StartMutedGuildAsync(guild =>
        {
            guild.HasMediaChannel = true;
            guild.SetOverwrite(guild.Forum.Id, guild.ModeratorRoleId, 0, SendMessages, 0);
            guild.SetOverwrite(guild.Media.Id, guild.ModeratorRoleId, 0, SendMessages, 0);
        });

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, LocksSection, this.Guild.Forum)
            .ShouldNotBeEmpty("forums are lock-checked");
        Findings(report, LocksSection, this.Guild.Media).ShouldBeEmpty();
    }

    /// <summary>
    ///     The bot's own role, which often has an allow overwrite such as Send Messages in the mod log, is left out like
    ///     Administrator roles, not reported as speaking while muted or locked.
    /// </summary>
    [Fact]
    public async Task Check_LeavesOutTheBotsOwnRole()
    {
        await this.StartMutedGuildAsync(guild =>
        {
            guild.BotPermissions =
                PlainBot | FakeGuild.ManageRolesPermission | FakeGuild.ManageChannelsPermission;
            guild.SetOverwrite(guild.ModLog.Id, guild.BotRoleId, 0, SendMessages, 0);
        });

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        report.ShouldContain("**Bot roles (excluded):** Grimoire");
        Findings(report, MutesSection, this.Guild.ModLog).ShouldBeEmpty();
        Findings(report, LocksSection, this.Guild.ModLog)
            .ShouldNotContain(finding =>
                finding.StartsWith("Roles can still post", StringComparison.Ordinal)
            );
    }

    /// <summary>
    ///     Only roles managed by a bot are left out. A staff role that the bot also holds is held by
    ///     people too, so its allow overwrite is still reported.
    /// </summary>
    [Fact]
    public async Task Check_StillReportsARoleTheBotHolds_ThatIsNotManaged()
    {
        await this.StartMutedGuildAsync(guild =>
        {
            guild.BotPermissions =
                PlainBot | FakeGuild.ManageRolesPermission | FakeGuild.ManageChannelsPermission;
            var staff = guild.AddRole("Staff");
            guild.GrantRole(guild.Bot, staff);
            guild.SetOverwrite(guild.ModLog.Id, staff, 0, SendMessages, 0);
        });

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, LocksSection, this.Guild.ModLog).ShouldNotBeEmpty();
    }

    /// <summary>
    ///     A channel @everyone can't see is not reported for a missing mute overwrite.
    /// </summary>
    [Fact]
    public async Task Check_LeavesOutAChannelThatEveryoneCannotSee()
    {
        await this.StartMutedGuildAsync(
            guild =>
                guild.SetOverwrite(
                    guild.Private.Id,
                    guild.Id,
                    0,
                    0,
                    FakeGuild.ViewChannelPermission
                ),
            g => [g.Private]
        );

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, MutesSection, this.Guild.Private).ShouldBeEmpty();
        Findings(report, LocksSection, this.Guild.Private).ShouldBeEmpty();
    }

    /// <summary>
    ///     A bot that can lock General, but has no overwrite of its own there, would lose Send Messages to the lock's
    ///     deny on @everyone, so it couldn't reply once General is locked.
    /// </summary>
    [Fact]
    public async Task Check_FlagsAChannelTheBotCannotReplyInOnceLocked()
    {
        await this.StartMutedGuildAsync(guild =>
            guild.BotPermissions =
                PlainBot
                | FakeGuild.ManageRolesPermission
                | FakeGuild.ManageChannelsPermission
                | FakeGuild.ManageMessagesPermission
                | TextLock
                | VoiceSpeak
        );

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, LocksSection, this.Guild.General)
            .ShouldContain(
                "I couldn't reply in these channels once they're locked: would lose Send Messages"
            );
    }

    /// <summary>
    ///     Voice and stage channels have a text chat, so the mute role denies Send Messages, Send TTS Messages and Add
    ///     Reactions there too, not only Connect and Speak.
    /// </summary>
    [Fact]
    public async Task MutesCreate_DeniesSendMessagesInVoiceAndStageChat()
    {
        await this.StartMutedGuildAsync(configureMuteRole: false);
        var interaction = this._bot.RunSlashCommand(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("create")
        );
        await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey("diagnostics-fix.md")
        );
        var roleId = (await this._bot.MuteRoleAsync())!.Value.Value;

        foreach (var channel in new[] { this.Guild.Voice, this.Guild.Stage })
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & VoiceMute).ShouldBe(
                VoiceMute,
                channel.Name
            );
    }

    /// <summary>
    ///     The diagnostics use the same voice set, so a voice channel whose mute overwrite denies only Connect and Speak
    ///     is flagged: muted members can type in its chat.
    /// </summary>
    [Fact]
    public async Task Check_FlagsAVoiceChannelWhoseChatMutedMembersCanUse()
    {
        await this.StartMutedGuildAsync(voiceMute: VoiceSpeak);

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, MutesSection, this.Guild.Voice).ShouldNotBeEmpty();
        Findings(report, MutesSection, this.Guild.Stage).ShouldNotBeEmpty();
    }

    /// <summary>
    ///     Starts the bot on a muted guild (see the class remarks). Channels <paramref name="unmuted" /> picks get no
    ///     mute overwrite. With <paramref name="configureMuteRole" /> false the role and overwrites are left out, for
    ///     <c>/Mutes Create</c> to make.
    /// </summary>
    /// <summary>
    ///     The report names a member whose own overwrite lets them post by the name the host stored and their id, and
    ///     lists the overwrite Fix would write in each channel.
    /// </summary>
    [Fact]
    public async Task Check_NamesMembers_AndListsEachChannelsChange()
    {
        await this.StartMutedGuildAsync(
            guild => guild.SetOverwrite(guild.General.Id, guild.User1.Id, 1, SendMessages, 0),
            unmuted: guild => [guild.ModLog]
        );

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, MutesSection, this.Guild.General)
            .ShouldContain(finding =>
                finding.EndsWith($": user1 ({this.Guild.User1.Id})", StringComparison.Ordinal)
            );
        report.ShouldContain(
            "- #modlog: Muted: deny **Add Reactions**, **Send Messages**, **Send Text-to-Speech Messages** and "
                + "**Send Messages in Threads**\n"
        );
    }

    private async Task StartMutedGuildAsync(
        Action<FakeGuild>? configureGuild = null,
        Func<FakeGuild, FakeChannel[]>? unmuted = null,
        bool configureMuteRole = true,
        int muteRolePosition = 1,
        bool secondGuild = false,
        ulong voiceMute = VoiceMute
    )
    {
        this._bot = await GrimoireTestBot.StartAsync(
            database,
            guild =>
            {
                guild.EveryonePermissions = EveryoneCanSpeak;
                configureGuild?.Invoke(guild);
                if (!configureMuteRole)
                    return;
                this._muteRoleId = guild.AddRole("Muted", position: muteRolePosition);
                var skipped = unmuted?.Invoke(guild) ?? [];
                foreach (var channel in guild.Channels.Where(channel => !skipped.Contains(channel)))
                    if (
                        channel.Type
                        is FakeChannel.TextType
                            or FakeChannel.ForumType
                            or FakeChannel.MediaType
                    )
                        guild.SetOverwrite(channel.Id, this._muteRoleId, 0, 0, TextLock);
                    else if (channel.Type is FakeChannel.VoiceType or FakeChannel.StageType)
                        guild.SetOverwrite(channel.Id, this._muteRoleId, 0, 0, voiceMute);
            },
            secondGuild: secondGuild
        );
        await this._bot.ConfigureModerationAsync();
        if (configureMuteRole)
            await this._bot.SetMuteRoleAsync(this._muteRoleId);
    }

    private async Task<(FakeReply Reply, string Report)> CheckAsync(
        FakeUser invoker,
        FakeChannel? channel = null
    )
    {
        var interaction = this._bot.RunSlashCommand(
            channel ?? this.Guild.General,
            "diagnostics",
            invoker,
            SlashOption.Subcommand("check")
        );
        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(ReportFile)
        );
        return (
            reply,
            this._bot.Rest.Requests.Last(interaction.IsOriginalResponseEdit).Files[ReportFile]
        );
    }

    /// <summary>
    ///     The issues listed for <paramref name="channel" /> in one section of the Markdown report, as "issue" or "issue:
    ///     detail". The file groups by issue (a bold line), then lists the channels under each fix: a list item each
    ///     with a detail, a list item each with its roles or members nested under it (the detail names them, comma
    ///     separated), or a table without.
    /// </summary>
    internal static List<string> Findings(string report, string section, FakeChannel channel)
    {
        List<string> found = [];
        var inSection = false;
        var inChannel = false;
        string? issue = null;
        List<string> targets = [];
        foreach (var line in report.Split('\n'))
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (inSection)
                    break;
                inSection = line[4..] == section;
            }
            else if (!inSection) { }
            else if (line.StartsWith("  - ", StringComparison.Ordinal))
            {
                if (inChannel)
                    targets.Add(line[4..]);
            }
            else if (line.StartsWith("    - ", StringComparison.Ordinal)) { }
            else
            {
                if (inChannel)
                    found.Add($"{issue}: {string.Join(", ", targets)}");
                inChannel = false;
                targets = [];
                if (line.Length == 0) { }
                else if (line.StartsWith("**", StringComparison.Ordinal))
                    issue = Regex.Match(line, @"^\*\*(.+?)\*\*").Groups[1].Value;
                else if (line.StartsWith("- ", StringComparison.Ordinal))
                    inChannel = Listed(line[2..], channel, issue!, found);
                else if (
                    line.StartsWith("| #", StringComparison.Ordinal)
                    && line.Trim('|')
                        .Split('|')
                        .Select(cell => cell.Trim())
                        .Any(cell => IsChannel(cell, channel))
                )
                    found.Add(issue!);
            }

        if (inChannel)
            found.Add($"{issue}: {string.Join(", ", targets)}");
        return found;
    }

    /// <summary>
    ///     A channel's list item: "#channel: detail" is added to <paramref name="found" /> now; a bare "#channel" is
    ///     the channel of the nested items that follow, so it returns true.
    /// </summary>
    private static bool Listed(string entry, FakeChannel channel, string issue, List<string> found)
    {
        var colon = entry.IndexOf(": ", StringComparison.Ordinal);
        if (!IsChannel(colon < 0 ? entry : entry[..colon], channel))
            return false;
        if (colon >= 0)
            found.Add($"{issue}{entry[colon..]}");
        return colon < 0;
    }

    private static bool IsChannel(string name, FakeChannel channel) =>
        name == $"#{channel.Name}"
        || name.StartsWith($"#{channel.Name} (", StringComparison.Ordinal);
}
