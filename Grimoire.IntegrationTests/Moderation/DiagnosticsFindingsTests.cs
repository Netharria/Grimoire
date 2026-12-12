// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics Check</c> gates and what the report says on a real guild cache, and the report that follows
///     <c>/Mutes Create</c> and <c>/Mutes Refresh</c>. The analysis on plain snapshots is unit tested in
///     <c>Features/Moderation/Diagnostics/</c>; these tests read the attached report, so the snapshot builder and the
///     cache are covered too.
/// </summary>
/// <remarks>
///     Most tests start from a "muted guild": @everyone may speak, and a <c>Muted</c> role denies the text set on text,
///     forum and media channels and the voice set on voice and stage channels, as <c>/Mutes Create</c> leaves it. So
///     the report has no findings until a test adds one.
/// </remarks>
[Collection("Test collection")]
public sealed class DiagnosticsFindingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    internal const string ReportFile = "server-diagnostics.txt";
    internal const string MutesSection = "Mutes may not work";
    internal const string LocksSection = "Locks may not work";

    private const string MuteRoleNotDenied =
        "The mute role doesn't stop muted members posting";

    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong TextLock = SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;
    private const ulong VoiceSpeak = Connect | Speak;

    /// <summary>What the mute role denies on voice and stage channels, which have a text chat but no threads.</summary>
    private const ulong VoiceMute = VoiceSpeak | SendMessages | SendTtsMessages | AddReactions;

    /// <summary>What @everyone holds in a usual server: it can see, type and talk.</summary>
    private const ulong EveryoneCanSpeak = FakeGuild.ViewChannelPermission | TextLock | VoiceSpeak;

    /// <summary>A bot without Administrator, Manage Roles or Manage Channels.</summary>
    private const ulong PlainBot = FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission;

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();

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
            reply.Embed!["title"]!.GetValue<string>().ShouldBe("Server diagnostics", member.Username);
            report.ShouldStartWith("Server diagnostics");
        }
    }

    /// <summary>Discord never offers the command in a DM, so <c>RequireGuild</c> is never reached from one.</summary>
    [Fact]
    public async Task Diagnostics_IsNotOfferedInDirectMessages()
    {
        await this.StartMutedGuildAsync();

        this._bot.Rest.RegisteredCommands["diagnostics"]["dm_permission"]?.GetValue<bool>().ShouldBe(false);
    }

    /// <summary>
    ///     A bot without Manage Roles or Manage Channels still answers, even from a channel it can't send in. Both
    ///     permissions are reported, and the mute role sitting above the bot is not: Manage Roles comes first.
    /// </summary>
    [Fact]
    public async Task Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone()
    {
        await this.StartMutedGuildAsync(guild => guild.BotPermissions = PlainBot, muteRolePosition: FakeGuild.RoleAboveTheBot);

        var (reply, _) = await this.CheckAsync(this.Guild.Admin, this.Guild.Private);

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description!.Split('\n').Where(line => line.StartsWith("- ", StringComparison.Ordinal)).ShouldBe([
            "- I don't have Manage Roles, so I can't mute, unmute or lock. *By hand:* give my role Manage Roles.",
            "- I don't have Manage Channels, so `/Lock` refuses. *By hand:* give my role Manage Channels."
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
        await this._bot.RunSlashCommandAndWaitAsync("diagnostics", this.Guild.Admin, SlashOption.Group("ignore",
            SlashOption.Subcommand("add", SlashOption.MentionableRole("items_0", this.Guild.ModeratorRoleId))));

        var (_, first) = await this.CheckAsync(this.Guild.Admin);
        var (_, other) = await this.CheckAsync(this.Guild.Admin, second.General);

        first.ShouldContain("Ignored roles: Moderator");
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

        this.Guild.SetOverwrite(this.Guild.General.Id, this.Guild.ModeratorRoleId, 0, SendMessages, 0);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));

        var report = await GrimoireTestBot.EventuallyAsync(async () => (await this.CheckAsync(this.Guild.Admin)).Report,
            text => Findings(text, MutesSection, this.Guild.General).Count > 0);
        Findings(report, MutesSection, this.Guild.General).ShouldBe([
            "Roles can still post while muted: Moderator"
        ]);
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
        foreach (var skipped in new[] { this.Guild.Announcements, this.Guild.PublicThread, this.Guild.PrivateThread, this.Guild.ForumPost })
            report.Contains($"#{skipped.Name}", StringComparison.Ordinal).ShouldBeFalse(skipped.Name);
        reply.Description!.ShouldContain("No problems found.");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Forum and media channels use the text set, so both are listed when the mute role isn't denied.</summary>
    [Fact]
    public async Task Check_ListsForumAndMediaChannels_WithoutAMuteOverwrite()
    {
        await this.StartMutedGuildAsync(guild => guild.HasMediaChannel = true, unmuted: g => [g.Forum, g.Media]);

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

        Findings(report, LocksSection, this.Guild.Forum).ShouldNotBeEmpty("forums are lock-checked");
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
            guild.BotPermissions = PlainBot | FakeGuild.ManageRolesPermission | FakeGuild.ManageChannelsPermission;
            guild.SetOverwrite(guild.ModLog.Id, guild.BotRoleId, 0, SendMessages, 0);
        });

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        report.ShouldContain("Bot roles (excluded): Grimoire");
        Findings(report, MutesSection, this.Guild.ModLog).ShouldBeEmpty();
        Findings(report, LocksSection, this.Guild.ModLog)
            .ShouldNotContain(finding => finding.StartsWith("Roles can still post", StringComparison.Ordinal));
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
            guild.BotPermissions = PlainBot | FakeGuild.ManageRolesPermission | FakeGuild.ManageChannelsPermission;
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
            guild => guild.SetOverwrite(guild.Private.Id, guild.Id, 0, 0, FakeGuild.ViewChannelPermission),
            unmuted: g => [g.Private]);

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
        await this.StartMutedGuildAsync(guild => guild.BotPermissions = PlainBot | FakeGuild.ManageRolesPermission
            | FakeGuild.ManageChannelsPermission | FakeGuild.ManageMessagesPermission | TextLock | VoiceSpeak);

        var report = (await this.CheckAsync(this.Guild.Admin)).Report;

        Findings(report, LocksSection, this.Guild.General)
            .ShouldContain("I couldn't reply in these channels once they're locked: would lose Send Messages");
    }

    /// <summary>
    ///     Voice and stage channels have a text chat, so the mute role denies Send Messages, Send TTS Messages and Add
    ///     Reactions there too, not only Connect and Speak.
    /// </summary>
    [Fact]
    public async Task MutesCreate_DeniesSendMessagesInVoiceAndStageChat()
    {
        await this.StartMutedGuildAsync(configureMuteRole: false);
        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));
        await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup, TimeSpan.FromSeconds(15));
        var roleId = (await this.Settings.GetConfiguredMuteRole(new GuildId(this.Guild.Id), cancellationToken: TestContext.Current.CancellationToken)).ShouldSucceed().ToNullable()!.Value.Value;

        foreach (var channel in new[] { this.Guild.Voice, this.Guild.Stage })
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & VoiceMute).ShouldBe(VoiceMute, channel.Name);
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

    /// <summary>With no allow overwrites, the follow-up uses the new role and finds nothing wrong.</summary>
    [Fact]
    public async Task MutesCreate_FollowUp_UsesTheNewRole_AndFindsNoProblems()
    {
        await this.StartMutedGuildAsync(configureMuteRole: false);

        var (embed, report) = await this.MutesFollowUpAsync("create");

        report.ShouldNotContain("No mute role");
        report.ShouldStartWith("Server diagnostics\n==================\n## Moderation\nAdministrator roles (excluded): ");
        report.ShouldContain("\n\nNo problems found.");
        report.ShouldNotContain("may not work");
        embed["description"]!.GetValue<string>().ShouldContain("\n\nNo problems found.");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Refresh's follow-up reports a role allowed to speak, unless it is ignored.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MutesRefresh_FollowUp_ReportsAnAllowedRole_UnlessIgnored(bool ignored)
    {
        await this.StartMutedGuildAsync(guild =>
            guild.SetOverwrite(guild.General.Id, guild.ModeratorRoleId, 0, SendMessages, 0));
        if (ignored)
            await this._bot.RunSlashCommandAndWaitAsync("diagnostics", this.Guild.Admin, SlashOption.Group("ignore",
                SlashOption.Subcommand("add", SlashOption.MentionableRole("items_0", this.Guild.ModeratorRoleId))));

        var (_, report) = await this.MutesFollowUpAsync("refresh");

        if (ignored)
        {
            report.ShouldContain("Ignored roles: Moderator\n");
            Findings(report, MutesSection, this.Guild.General).ShouldBeEmpty();
            Findings(report, LocksSection, this.Guild.General).ShouldBeEmpty();
        }
        else
        {
            Findings(report, MutesSection, this.Guild.General)
                .ShouldBe(["Roles can still post while muted: Moderator"]);
            Findings(report, LocksSection, this.Guild.General)
                .ShouldBe(["Roles can still post once these channels are locked: Moderator"]);
        }
    }

    /// <summary>A channel Create couldn't set is named in the reply, then listed in the follow-up.</summary>
    [Fact]
    public async Task MutesCreate_FollowUp_ListsAChannelItCouldNotSet()
    {
        await this.StartMutedGuildAsync(guild => guild.BotPermissions = PlainBot | FakeGuild.ManageRolesPermission,
            configureMuteRole: false);

        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));
        var report = (await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup, TimeSpan.FromSeconds(15))).Files[ReportFile];

        this._bot.Rest.Requests.Where(interaction.IsOriginalResponseEdit).Last().Json!["embeds"]![0]!["description"]!
            .GetValue<string>().ShouldEndWith($"was not able to set permissions for the following channels. {this.Guild.Private.Mention}");
        Findings(report, MutesSection, this.Guild.Private).ShouldBe([MuteRoleNotDenied]);
        Findings(report, MutesSection, this.Guild.General).ShouldBeEmpty();
    }

    /// <summary>
    ///     Starts the bot on a muted guild (see the class remarks). Channels <paramref name="unmuted" /> picks get no
    ///     mute overwrite. With <paramref name="configureMuteRole" /> false the role and overwrites are left out, for
    ///     <c>/Mutes Create</c> to make.
    /// </summary>
    private async Task StartMutedGuildAsync(Action<FakeGuild>? configureGuild = null,
        Func<FakeGuild, FakeChannel[]>? unmuted = null, bool configureMuteRole = true, int muteRolePosition = 1,
        bool secondGuild = false, ulong voiceMute = VoiceMute)
    {
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.EveryonePermissions = EveryoneCanSpeak;
            configureGuild?.Invoke(guild);
            if (!configureMuteRole)
                return;
            this._muteRoleId = guild.AddRole("Muted", position: muteRolePosition);
            var skipped = unmuted?.Invoke(guild) ?? [];
            foreach (var channel in guild.Channels.Where(channel => !skipped.Contains(channel)))
                if (channel.Type is FakeChannel.TextType or FakeChannel.ForumType or FakeChannel.MediaType)
                    guild.SetOverwrite(channel.Id, this._muteRoleId, 0, 0, TextLock);
                else if (channel.Type is FakeChannel.VoiceType or FakeChannel.StageType)
                    guild.SetOverwrite(channel.Id, this._muteRoleId, 0, 0, voiceMute);
        }, secondGuild: secondGuild);
        await this._bot.ConfigureModerationAsync();
        if (configureMuteRole)
            (await this.Settings.SetMuteRole(new GuildId(this.Guild.Id), new ModeratorId(this.Guild.Owner.Id),
                new RoleId(this._muteRoleId))).ShouldBeSaved();
    }

    private async Task<(FakeReply Reply, string Report)> CheckAsync(FakeUser invoker, FakeChannel? channel = null)
    {
        var interaction = this._bot.RunSlashCommand(channel ?? this.Guild.General, "diagnostics", invoker,
            SlashOption.Subcommand("check"));
        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction,
            request => request.Files.ContainsKey(ReportFile));
        return (reply, this._bot.Rest.Requests.Last(interaction.IsOriginalResponseEdit).Files[ReportFile]);
    }

    private async Task<(JsonNode Embed, string Report)> MutesFollowUpAsync(string subcommand)
    {
        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand(subcommand));
        var followUp = await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup, TimeSpan.FromSeconds(15));
        return (followUp.Json!["embeds"]![0]!, followUp.Files[ReportFile]);
    }

    /// <summary>
    ///     The issues listed for <paramref name="channel" /> in one section of the report file, as "issue" or "issue:
    ///     detail". The file groups by issue, then lists the channels under each fix, one per line with a detail or in
    ///     columns without.
    /// </summary>
    internal static List<string> Findings(string report, string section, FakeChannel channel)
    {
        List<string> found = [];
        var lines = report.Split('\n');
        var inSection = false;
        string? issue = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var isHeading = index + 1 < lines.Length && lines[index + 1].StartsWith("---", StringComparison.Ordinal);
            if (isHeading)
            {
                if (inSection)
                    break;
                inSection = line == section;
                index++;
            }
            else if (!inSection || line.Length == 0)
            {
            }
            else if (!line.StartsWith(' '))
                issue = System.Text.RegularExpressions.Regex.Replace(line, @" \(\d+ channels?\)$", "");
            else if (line.StartsWith("    ", StringComparison.Ordinal))
            {
                var entry = line.Trim();
                var colon = entry.IndexOf(": ", StringComparison.Ordinal);
                var names = colon < 0 ? System.Text.RegularExpressions.Regex.Split(entry, " {2,}") : [entry[..colon]];
                if (names.Any(name => IsChannel(name, channel)))
                    found.Add(colon < 0 ? issue! : $"{issue}{entry[colon..]}");
            }
        }

        return found;
    }

    private static bool IsChannel(string name, FakeChannel channel)
        => name == $"#{channel.Name}" || name.StartsWith($"#{channel.Name} (", StringComparison.Ordinal);
}
