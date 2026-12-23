// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     The guild-wide half of the analysis, worked out once: what's left out, who's checked, the setup problems, and
///     the channels to check.
/// </summary>
/// <param name="Candidates">The roles checked in each channel: all but @everyone, the mute role and those left out.</param>
/// <param name="ChecksBot">False for an Administrator bot, or one without Manage Roles in the server.</param>
/// <param name="Plan">What <c>/Diagnostics Fix</c> would change, for the bits it would leave out.</param>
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
    bool ChecksBot,
    FixPlan Plan)
{
    /// <summary>The layout as the plan's category edits leave it, which says what the bot may write elsewhere.</summary>
    public GuildLayout Writable { get; } = Plan.CategoriesApplied(Layout);
}

/// <summary>
///     Where the mute role and channel locks would fail to stop someone, and where the bot couldn't lock or reply.
///     Pure. <see cref="Analyze" /> is <see cref="Scope" />, then <see cref="Check" /> on each channel (nothing for a
///     channel without checks), then <see cref="Result" />; <see cref="Part" /> hands the same steps to the shared
///     diagnostics, which run the channels in batches between progress updates.
/// </summary>
public static class ModerationDiagnostics
{
    private static readonly Seq<DiscordPermission> NeededToReply =
    [
        DiscordPermission.ViewChannel, DiscordPermission.SendMessages, DiscordPermission.EmbedLinks,
        DiscordPermission.AddReactions
    ];

    /// <summary>Moderation's part of the diagnostics: its rules while Moderation is on.</summary>
    public static DiagnosticsPart Part { get; } = new(Module.Moderation, state =>
        state.Settings.Moderation.Map(config =>
            Rules(Optional(config.MuteRole), state.Settings.Ignores.IfNone(DiagnosticsIgnoreList.Empty))));

    /// <summary>
    ///     Moderation's rules with this mute role and ignore list: the mute role's denies and the bot's overwrites for
    ///     Fix, and every channel's checks.
    /// </summary>
    [Pure]
    public static ModuleRules Rules(Option<RoleId> muteRole, DiagnosticsIgnoreList ignores) =>
        new(Module.Moderation,
            layout => ModerationChanges.Of(layout, MuteRoleState.Of(muteRole, layout)),
            layout => Scanning(Scope(layout, muteRole, ignores), []))
        {
            Done = ModerationDiagnosticsEmbeds.Done,
            NothingToChange = ModerationDiagnosticsEmbeds.NothingToChange
        };

    [Pure]
    private static ModuleScan Scanning(DiagnosticsScope scope, Seq<ChannelFinding> found) =>
        new(batch => Scanning(scope, found + batch.Bind(channel => Check(scope, channel))),
            () => Findings(scope.Layout, Result(scope, found)));

    /// <summary>The result in the report's terms: Check's section with Fix's plan, and Fix's "Still to do".</summary>
    [Pure]
    public static PartFindings Findings(GuildLayout layout, DiagnosticsResult result) =>
        new(Module.Moderation, result.Problems, result.Automatic)
        {
            Section = plan => ModerationDiagnosticsEmbeds.Module(layout, result, plan),
            Still = (still, style) => ModerationDiagnosticsEmbeds.Section(result, still, style)
        };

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
        var ignored =
            roles.Filter(role => ignores.Roles.Contains(role.Id) && !IsAdministrator(role) && !role.IsBotRole);
        var state = MuteRoleState.Of(muteRole, layout);
        var candidates = roles.Filter(role => !IsAdministrator(role) && !role.IsBotRole
                                                                     && !ignores.Roles.Contains(role.Id)
                                                                     && !muteRole.Exists(mute => mute == role.Id));
        var setup = Setup(layout.Bot, state);
        var checksBot = !layout.Bot.Permissions.HasPermission(DiscordPermission.Administrator)
                        && !setup.Exists(finding => finding is GuildFinding.BotMissingManageRoles);

        return new DiagnosticsScope(layout, layout.Groups(), state, administrators, bots, ignored,
            toSet(ignores.Members), candidates, setup, checksBot,
            FixPlan.Of(layout, ModerationChanges.Of(layout, state)));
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

    /// <summary>The findings, with the server permissions the bot lacks as a setup problem when any channel needs them.</summary>
    [Pure]
    public static DiagnosticsResult Result(DiagnosticsScope scope, Seq<ChannelFinding> channels)
    {
        var missing = MissingInServer(scope, channels);
        return new DiagnosticsResult(scope.AdministratorRoles, scope.BotRoles, scope.IgnoredRoles,
            toSeq(scope.IgnoredMembers.OrderBy(member => member.Value)),
            missing.IsEmpty ? scope.Setup : scope.Setup.Add(new GuildFinding.BotMissingServerPermissions(missing)),
            channels);
    }

    /// <summary>
    ///     Each permission of <c>BotNeeds.Server</c> the bot lacks in the server, with the channels where it's wanted:
    ///     where Fix's plan left it out, where a finding asks for it, and the voice channels Fix can't edit without
    ///     Connect, for Connect and each bit of their lock set. A permission no channel wants isn't listed. Nothing for
    ///     an Administrator.
    /// </summary>
    [Pure]
    private static Seq<MissingPermission> MissingInServer(DiagnosticsScope scope, Seq<ChannelFinding> channels)
    {
        var bot = scope.Layout.Bot.Permissions;
        if (bot.HasPermission(DiscordPermission.Administrator))
            return [];

        Seq<(ChannelId Channel, DiscordPermission Permission)> wanted =
        [
            .. scope.Plan.Trimmed.Map(bit => (bit.Channel.Id, bit.Permission)),
            .. channels.Bind(finding => Wanted(finding.Remedy).Map(permission => (finding.Channel.Id, permission))),
            .. scope.Plan.Blocked.Bind(blocked =>
                Wanted(blocked.Remedy).Map(permission => (blocked.Channel.Id, permission))),
            .. scope.Plan.Blocked
                .Filter(blocked => blocked.Remedy is Remedy.GrantIn(_, var permissions) &&
                                   permissions.Exists(bit => bit == DiscordPermission.Connect))
                .Bind(blocked => toSeq(LockPermissions.SetFor(blocked.Channel.Type))
                    .Map(permission => (blocked.Channel.Id, permission)))
        ];
        return toSeq(BotNeeds.Server)
            .Filter(permission => !bot.HasPermission(permission))
            .Map(permission => new MissingPermission(permission, scope.Layout.Channels
                .Filter(channel => wanted.Exists(entry => entry.Channel == channel.Channel.Id
                                                          && entry.Permission == permission))
                .Map(channel => channel.Channel)))
            .Filter(missing => !missing.Channels.IsEmpty);
    }

    /// <summary>The permission a remedy asks the bot's role for, if it asks for one.</summary>
    [Pure]
    private static Seq<DiscordPermission> Wanted(Remedy remedy) => remedy switch
    {
        Remedy.GrantInServer(_, var permission) => [permission],
        Remedy.GrantIn(_, var permissions) => permissions,
        Remedy.Automatic or Remedy.AllowOrIgnore or Remedy.ChooseAnotherChannel or Remedy.MoveBotAbove
            or Remedy.RemoveReward => []
    };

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
    private static bool IsAdministrator(RoleSnapshot role) =>
        role.Permissions.HasPermission(DiscordPermission.Administrator);

    [Pure]
    private static Seq<GuildFinding> Setup(MemberSnapshot bot, MuteRoleState muteRole)
    {
        bool Has(DiscordPermission permission) =>
            bot.Permissions.HasPermission(DiscordPermission.Administrator) || bot.Permissions.HasPermission(permission);

        var role = muteRole switch
        {
            MuteRoleState.NotConfigured => Some<GuildFinding>(new GuildFinding.MuteRoleNotConfigured()),
            MuteRoleState.Missing => Some<GuildFinding>(new GuildFinding.MuteRoleMissing()),
            MuteRoleState.Present => Option<GuildFinding>.None
        };
        var rank = !Has(DiscordPermission.ManageRoles)
            ? Some<GuildFinding>(new GuildFinding.BotMissingManageRoles())
            : muteRole is MuteRoleState.Present(var present) && present.Position >= bot.TopRolePosition
                ? Some<GuildFinding>(new GuildFinding.MuteRoleAboveBot())
                : None;
        var channels = Has(DiscordPermission.ManageChannels)
            ? None
            : Some<GuildFinding>(new GuildFinding.BotMissingManageChannels());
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
            return [new ChannelFinding.MuteRoleNotDenied(channel.Channel, BotRemedy(scope, channel, muted & set))];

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
        var inTarget = EffectivePermissions.OfBot(scope.Layout, channel);
        var inParent = channel.Channel.Parent.Bind(scope.Groups.Categories.Find)
            .Map(parent => EffectivePermissions.OfBot(scope.Layout, parent));
        var allows = Overwrites.BotAllows(channel.Overwrites, bot);

        var cannotLock = IsLockable(type)
            ? LockPermissions.BotLacks(new LockTarget.Channel(channel.Channel, set), inTarget, bot.Permissions,
                inParent, allows)
            : None;
        var threads = HasThreads(type)
            ? LockPermissions.BotLacks(new LockTarget.Thread(channel.Channel), inTarget, bot.Permissions, inParent,
                allows)
            : None;
        var reply = CanReply(type) && cannotLock.IsNone
            ? NeededToReply.Find(permission => !EffectivePermissions.OfBot(scope.Layout, Locked(scope.Layout.Guild, channel, set))
                .HasPermission(permission))
            : None;

        return cannotLock.Map(ChannelFinding (missing) =>
                       new ChannelFinding.BotCannotLock(channel.Channel, missing, LockRemedy(scope, channel, missing)))
                   .ToSeq()
               + threads.Map(ChannelFinding (missing) =>
                   new ChannelFinding.BotCannotLockThreads(channel.Channel, missing,
                       BotRemedy(scope, channel, new DiscordPermissions(missing)))).ToSeq()
               + reply.Map(ChannelFinding (missing) =>
                   new ChannelFinding.CannotReplyWhenLocked(channel.Channel, missing,
                       BotRemedy(scope, channel, new DiscordPermissions(missing)))).ToSeq();
    }

    /// <summary>
    ///     Whether <c>/Diagnostics Fix</c> could resolve a finding by writing <paramref name="needed" /> in the channel,
    ///     with every channel fixed with it: what <c>Remedies.ForBot</c> says, then, when the bot may not write one of
    ///     those bits there, the server grant for the first of them.
    /// </summary>
    [Pure]
    private static Remedy BotRemedy(DiagnosticsScope scope, ChannelLayout channel, DiscordPermissions needed)
    {
        var group = scope.Groups.For(channel);
        var remedy = Remedies.ForBot(group.Map(member => (member.Channel, EffectivePermissions.OfBot(scope.Layout, member))));
        if (remedy is not Remedy.Automatic)
            return remedy;

        var writable = BotWrites.CanWriteAll(scope.Writable, group);
        return toSeq(needed).Find(bit => !writable.HasPermission(bit)).Match(
            Remedy (bit) => new Remedy.GrantInServer(FixedAt(scope, channel), bit),
            () => remedy);
    }

    /// <summary>
    ///     <c>/Lock</c>'s missing permission: View Channel, Connect or Manage Roles as Fix's remedy; a lock bit only by
    ///     hand.
    /// </summary>
    [Pure]
    private static Remedy LockRemedy(DiagnosticsScope scope, ChannelLayout channel, DiscordPermission missing) =>
        missing is DiscordPermission.ViewChannel or DiscordPermission.ManageRoles
        || (missing is DiscordPermission.Connect && !EffectivePermissions.OfBot(scope.Layout, channel).HasPermission(missing))
            ? BotRemedy(scope, channel, DiscordPermissions.None)
            : new Remedy.GrantInServer(FixedAt(scope, channel), missing);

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

    /// <summary>
    ///     The mute role's deny on channels a muted member could post in but where nobody muted can post today, which
    ///     Fix adds.
    /// </summary>
    [Pure]
    public static int Preventive(FixPlan plan, DiagnosticsResult result) => PreventiveChannels(plan, result).Count;

    /// <summary>The channels <see cref="Preventive" /> counts.</summary>
    [Pure]
    public static Seq<ChannelId> PreventiveChannels(FixPlan plan, DiagnosticsResult result)
    {
        var leaking = toSet(result.Channels
            .Filter(finding => finding is ChannelFinding.MuteRoleNotDenied)
            .Map(finding => finding.Channel.Id));
        return plan.Edits
            .Filter(edit => edit.Purposes.Contains(ModerationFixReasons.MuteRoleDeny)
                            && IsMuteChecked(edit.Channel.Type)
                            && !leaking.Contains(edit.Channel.Id))
            .Map(edit => edit.Channel.Id)
            .Distinct();
    }
}
