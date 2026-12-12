// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using System.Text;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     The guild-wide half of the analysis, worked out once: what's left out, who's checked, the setup problems, and
///     the channels to check.
/// </summary>
/// <param name="Candidates">The roles checked in each channel: all but @everyone, the mute role and those left out.</param>
/// <param name="ChecksBot">False for an Administrator bot, or one without Manage Roles in the server.</param>
public sealed record DiagnosticsScope(
    GuildLayout Layout,
    SyncGroups Groups,
    MuteRoleState MuteRole,
    Seq<RoleSnapshot> AdministratorRoles,
    Seq<RoleSnapshot> BotRoles,
    Seq<RoleSnapshot> IgnoredRoles,
    Set<UserId> IgnoredMembers,
    Seq<RoleSnapshot> Candidates,
    Seq<GuildFinding> Setup,
    bool ChecksBot);

/// <summary>
///     Where the mute role and channel locks would fail to stop someone, and where the bot couldn't lock or reply.
///     Pure. <see cref="Analyze" /> is <see cref="Scope" />, then <see cref="Check" /> on each channel (nothing for a
///     channel without checks), then <see cref="Result" />; the effect runs the channels in batches between progress
///     updates.
/// </summary>
public static class ModerationDiagnostics
{
    private static readonly Seq<DiscordPermission> NeededToReply =
    [
        DiscordPermission.ViewChannel, DiscordPermission.SendMessages, DiscordPermission.EmbedLinks,
        DiscordPermission.AddReactions
    ];

    [Pure]
    public static DiagnosticsResult Analyze(GuildLayout layout, Option<RoleId> muteRole, DiagnosticsIgnoreList ignores)
    {
        var scope = Scope(layout, muteRole, ignores);
        return Result(scope, layout.Channels.Bind(channel => Check(scope, channel)));
    }

    [Pure]
    public static DiagnosticsScope Scope(GuildLayout layout, Option<RoleId> muteRole, DiagnosticsIgnoreList ignores)
    {
        var everyone = layout.Everyone.Id;
        var roles = layout.Roles.Filter(role => role.Id != everyone);
        var administrators = roles.Filter(IsAdministrator);
        var bots = roles.Filter(role => role.IsBotRole && !IsAdministrator(role));
        var ignored = roles.Filter(role => ignores.Roles.Contains(role.Id) && !IsAdministrator(role) && !role.IsBotRole);
        var state = MuteRoleState.Of(muteRole, layout);
        var candidates = roles.Filter(role => !IsAdministrator(role) && !role.IsBotRole
                                              && !ignores.Roles.Contains(role.Id)
                                              && !muteRole.Exists(mute => mute == role.Id));
        var setup = Setup(layout.Bot, state);
        var checksBot = !layout.Bot.Permissions.HasPermission(DiscordPermission.Administrator)
                        && !setup.Exists(finding => finding is GuildFinding.BotMissingManageRoles);

        return new DiagnosticsScope(layout, layout.Groups(), state, administrators, bots, ignored,
            toSet(ignores.Members), candidates, setup, checksBot);
    }

    /// <summary>The channel's findings, mutes first, each with its remedy.</summary>
    [Pure]
    public static Seq<ChannelFinding> Check(DiagnosticsScope scope, ChannelLayout channel)
    {
        var type = channel.Channel.Type;
        var set = LockPermissions.SetFor(type);
        return (IsMuteChecked(type) ? Mutes(scope, channel, set) : [])
               + (IsLeakChecked(type) ? LockLeaks(scope, channel, set) : [])
               + (scope.ChecksBot ? Bot(scope, channel, set) : []);
    }

    [Pure]
    public static DiagnosticsResult Result(DiagnosticsScope scope, Seq<ChannelFinding> channels) =>
        new(scope.AdministratorRoles, scope.BotRoles, scope.IgnoredRoles,
            toSeq(scope.IgnoredMembers.OrderBy(member => member.Value)), scope.Setup, channels);

    /// <summary>Moderation's tags on the command's root span: the setup problems and the channels each action fails in.</summary>
    [Pure]
    public static Tags Tags(DiagnosticsResult result) =>
        Functional.Telemetry.Tags.Of(
            (TelemetryNames.DiagnosticsSetup, result.Setup.Count),
            (TelemetryNames.DiagnosticsMuteChannels, result.ChannelsAffected(Affects.Mutes)),
            (TelemetryNames.DiagnosticsLockChannels, result.ChannelsAffected(Affects.Locks)));

    /// <summary>Text, forum, voice, stage and media channels: those a muted member could post or speak in.</summary>
    [Pure]
    public static bool IsMuteChecked(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.GuildForum or DiscordChannelType.Voice
            or DiscordChannelType.Stage or DiscordChannelType.GuildMedia;

    /// <summary>The channels <c>/Lock</c> locks through @everyone's overwrite, but not categories.</summary>
    [Pure]
    private static bool IsLeakChecked(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.GuildForum or DiscordChannelType.Voice
            or DiscordChannelType.Stage;

    [Pure]
    private static bool IsLockable(DiscordChannelType type) =>
        IsLeakChecked(type) || type is DiscordChannelType.Category;

    [Pure]
    private static bool HasThreads(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.GuildForum or DiscordChannelType.GuildMedia;

    [Pure]
    private static bool CanReply(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.Voice or DiscordChannelType.Stage;

    [Pure]
    private static bool IsAdministrator(RoleSnapshot role) => role.Permissions.HasPermission(DiscordPermission.Administrator);

    [Pure]
    private static Seq<GuildFinding> Setup(MemberSnapshot bot, MuteRoleState muteRole)
    {
        bool Has(DiscordPermission permission) =>
            bot.Permissions.HasPermission(DiscordPermission.Administrator) || bot.Permissions.HasPermission(permission);

        var role = muteRole switch
        {
            MuteRoleState.NotConfigured => Some(GuildFinding.MuteRoleNotConfigured),
            MuteRoleState.Missing => Some(GuildFinding.MuteRoleMissing),
            MuteRoleState.Present => Option<GuildFinding>.None,
            _ => throw new UnreachableException($"Unhandled mute role state {muteRole}.")
        };
        var rank = !Has(DiscordPermission.ManageRoles)
            ? Some(GuildFinding.BotMissingManageRoles)
            : muteRole is MuteRoleState.Present(var present) && present.Position >= bot.TopRolePosition
                ? Some(GuildFinding.MuteRoleAboveBot)
                : None;
        var channels = Has(DiscordPermission.ManageChannels) ? None : Some(GuildFinding.BotMissingManageChannels);
        return role.ToSeq() + rank.ToSeq() + channels.ToSeq();
    }

    /// <summary>
    ///     If a member holding only the mute role can use the channel, that's its one mute finding; otherwise each
    ///     role that keeps a permission of the set while muted, and each member overwrite that allows one.
    /// </summary>
    [Pure]
    private static Seq<ChannelFinding> Mutes(DiagnosticsScope scope, ChannelLayout channel, DiscordPermissions set)
    {
        if (scope.MuteRole is not MuteRoleState.Present(var mute))
            return [];

        var guild = scope.Layout.Guild;
        var everyone = scope.Layout.Everyone.Permissions;
        var muted = EffectivePermissions.In(channel, guild, everyone | mute.Permissions, [mute.Id], None);
        if (muted.HasAnyPermission(set))
            return [new ChannelFinding.MuteRoleNotDenied(channel.Channel, BotRemedy(scope, channel))];

        var roles = scope.Candidates.Filter(role => EffectivePermissions
            .In(channel, guild, everyone | mute.Permissions | role.Permissions, [mute.Id, role.Id], None)
            .HasAnyPermission(set));
        return Leaks(scope, channel, Affects.Mutes, roles, set);
    }

    /// <summary>The channel as the lock would leave it, then each role and member overwrite that still allows the set.</summary>
    [Pure]
    private static Seq<ChannelFinding> LockLeaks(DiagnosticsScope scope, ChannelLayout channel, DiscordPermissions set)
    {
        var locked = Locked(scope.Layout.Guild, channel, set);
        var everyone = scope.Layout.Everyone.Permissions;
        var roles = scope.Candidates.Filter(role => EffectivePermissions
            .In(locked, scope.Layout.Guild, everyone | role.Permissions, [role.Id], None)
            .HasAnyPermission(set));
        return Leaks(scope, channel, Affects.Locks, roles, set);
    }

    [Pure]
    private static Seq<ChannelFinding> Leaks(DiagnosticsScope scope, ChannelLayout channel, Affects affects,
        Seq<RoleSnapshot> roles, DiscordPermissions set)
    {
        var remedy = new Remedy.AllowOrIgnore(FixedAt(scope, channel));
        var members = channel.Overwrites.Choose(entry =>
            entry.Target is OverwriteTarget.Member(var user)
            && user != scope.Layout.Bot.User.Id
            && !scope.IgnoredMembers.Contains(user)
            && entry.Value.Allowed.HasAnyPermission(set)
            && !entry.Value.Denied.HasPermission(DiscordPermission.ViewChannel)
                ? Some(user)
                : None);
        return (roles.IsEmpty ? [] : [new ChannelFinding.RolesLeak(channel.Channel, affects, roles, remedy)])
               + (members.IsEmpty
                   ? []
                   : Seq<ChannelFinding>(new ChannelFinding.MembersLeak(channel.Channel, affects, members, remedy)));
    }

    /// <summary>
    ///     <c>/Lock</c>'s own rule for the channel and its threads, then whether the bot could still reply once the
    ///     channel is locked, asked only when it can lock it.
    /// </summary>
    [Pure]
    private static Seq<ChannelFinding> Bot(DiagnosticsScope scope, ChannelLayout channel, DiscordPermissions set)
    {
        var type = channel.Channel.Type;
        var bot = scope.Layout.Bot;
        var inTarget = BotIn(scope.Layout, channel);
        var inParent = channel.Channel.Parent.Bind(scope.Groups.Categories.Find).Map(parent => BotIn(scope.Layout, parent));
        var allows = Overwrites.BotAllows(channel.Overwrites, bot);
        var remedy = BotRemedy(scope, channel);

        var cannotLock = IsLockable(type)
            ? LockPermissions.BotLacks(new LockTarget.Channel(channel.Channel, set), inTarget, bot.Permissions,
                inParent, allows)
            : None;
        var threads = HasThreads(type)
            ? LockPermissions.BotLacks(new LockTarget.Thread(channel.Channel), inTarget, bot.Permissions, inParent,
                allows)
            : None;
        var reply = CanReply(type) && cannotLock.IsNone
            ? NeededToReply.Find(permission => !BotIn(scope.Layout, Locked(scope.Layout.Guild, channel, set))
                .HasPermission(permission))
            : None;

        return cannotLock.Map(ChannelFinding (missing) =>
                   new ChannelFinding.BotCannotLock(channel.Channel, missing, remedy)).ToSeq()
               + threads.Map(ChannelFinding (missing) =>
                   new ChannelFinding.BotCannotLockThreads(channel.Channel, missing, remedy)).ToSeq()
               + reply.Map(ChannelFinding (missing) =>
                   new ChannelFinding.CannotReplyWhenLocked(channel.Channel, missing, remedy)).ToSeq();
    }

    /// <summary>
    ///     The report for the unported <c>/Mutes Create</c> and <c>/Mutes Refresh</c> follow-up: the same analysis and
    ///     wording as <c>/Diagnostics Check</c>, over the guild as DSharpPlus's cache holds it.
    /// </summary>
    [Obsolete("Bridge for /Mutes until it calls /Diagnostics Fix; ported code uses ModerationDiagnostics<RT>.Report.")]
    public static DiscordMessageBuilder Bridge(DiscordGuild guild, DiscordMember bot, RoleId muteRole,
        IEnumerable<DiagnosticsTarget> ignored)
    {
        var layout = GuildLayout.From(guild, bot);
        var ignores = DiagnosticsIgnoreList.Empty.Add(ignored).Document;
        var result = Analyze(layout, Some(muteRole), ignores);
        var plan = FixPlan.Of(layout, MuteRoleState.Of(Some(muteRole), layout));
        var diagnosis = new Diagnosis(layout, [ModerationDiagnosticsEmbeds.Module(layout, result, plan)], [], plan);
        var reply = DiagnosticsEmbeds.Report(diagnosis);
        return reply.File.Match(
            file => new DiscordMessageBuilder().AddEmbed(reply.Embed)
                .AddFile(file.Name, new MemoryStream(Encoding.UTF8.GetBytes(file.Text))),
            () => new DiscordMessageBuilder().AddEmbed(reply.Embed));
    }

    /// <summary>The bot's permissions in the channel: its server permissions, its roles' overwrites and its own.</summary>
    [Pure]
    public static DiscordPermissions BotIn(GuildLayout layout, ChannelLayout channel) =>
        EffectivePermissions.In(channel, layout.Guild, layout.Bot.Permissions, layout.Bot.Roles,
            Some(layout.Bot.User.Id));

    /// <summary>Whether <c>/Diagnostics Fix</c> could change the channel, with every channel fixed with it.</summary>
    [Pure]
    private static Remedy BotRemedy(DiagnosticsScope scope, ChannelLayout channel) =>
        Remedies.ForBot(scope.Groups.For(channel).Map(member => (member.Channel.Id, BotIn(scope.Layout, member))));

    /// <summary>Where the channel's overwrites are fixed: its category when it's synced with one.</summary>
    [Pure]
    private static ChannelId FixedAt(DiagnosticsScope scope, ChannelLayout channel) =>
        scope.Groups.For(channel).Head.Map(head => head.Channel.Id).IfNone(channel.Channel.Id);

    /// <summary>The channel with the lock's change to @everyone's overwrite.</summary>
    [Pure]
    private static ChannelLayout Locked(GuildId guild, ChannelLayout channel, DiscordPermissions set)
    {
        var everyone = new OverwriteTarget.Role(new RoleId(guild.Value));
        var locked = LockPermissions.Locked(Overwrites.Everyone(channel.Overwrites, guild), set);
        return channel with
        {
            Overwrites = channel.Overwrites.Filter(entry => entry.Target != everyone)
                .Add(new OverwriteSnapshot(everyone, locked))
        };
    }
}

/// <summary>
///     Moderation's checks as an effect: the analysis over every channel in batches, with a counted progress update
///     after each batch on a server with more channels than one batch.
/// </summary>
public static class ModerationDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The channels checked between two counted updates.</summary>
    public const int BatchSize = 100;

    public static Eff<RT, DiagnosticsResult> Check(GuildLayout layout, Option<RoleId> muteRole,
        DiagnosticsIgnoreList ignores)
    {
        var scope = ModerationDiagnostics.Scope(layout, muteRole, ignores);
        return toSeq(layout.Channels.Chunk(BatchSize))
            .Fold(Eff<RT, (Seq<ChannelFinding> Found, int Done)>.Pure(([], 0)),
                (sofar, batch) => sofar.Bind(state => Batch(scope, state, toSeq(batch))))
            .Map(state => ModerationDiagnostics.Result(scope, state.Found));
    }

    private static Eff<RT, (Seq<ChannelFinding> Found, int Done)> Batch(DiagnosticsScope scope,
        (Seq<ChannelFinding> Found, int Done) state, Seq<ChannelLayout> batch)
    {
        var found = state.Found + batch.Bind(channel => ModerationDiagnostics.Check(scope, channel));
        var done = state.Done + batch.Count;
        var total = scope.Layout.Channels.Count;
        return Effect.When(total > BatchSize && done < total,
                Command<RT>.Progress(DiagnosticsEmbeds.Title, DiagnosticsEmbeds.Checked(done, total), done, total))
            .Map(_ => (found, done));
    }
}
