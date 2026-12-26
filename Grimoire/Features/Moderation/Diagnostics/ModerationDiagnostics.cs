// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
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
///     Where the mute role and channel locks would fail to stop someone, and where the bot couldn't lock or reply.
///     Pure. <see cref="Analyze" /> is <see cref="Scope" />, then <see cref="Check" /> on each channel (nothing for a
///     channel without checks), then <see cref="Result" />; <see cref="Part" /> hands the same steps to the shared
///     diagnostics, which run the channels in batches between progress updates.
/// </summary>
public static class ModerationDiagnostics
{
    private static readonly Seq<DiscordPermission> _neededToReply =
    [
        DiscordPermission.ViewChannel,
        DiscordPermission.SendMessages,
        DiscordPermission.EmbedLinks,
        DiscordPermission.AddReactions,
    ];

    /// <summary>Moderation's part of the diagnostics: its rules while Moderation is on.</summary>
    public static DiagnosticsPart Part { get; } =
        new(Module.Moderation, state =>
            state.Settings.Moderation.Map(config =>
                Rules(
                    Optional(config.MuteRole),
                    state.Settings.Ignores.IfNone(DiagnosticsIgnoreList.Empty)
                )
            )
        );

    /// <summary>
    ///     Moderation's rules with this mute role and ignore list: the mute role's denies and the bot's overwrites for
    ///     Fix, and every channel's checks.
    /// </summary>
    [Pure]
    public static ModuleRules Rules(Option<RoleId> muteRole, DiagnosticsIgnoreList ignores) =>
        new(
            Module.Moderation,
            layout => ModerationChanges.Of(layout, MuteRoleState.Of(muteRole, layout)),
            layout => Scanning(Scope(layout, muteRole, ignores), [])
        )
        {
            Done = ModerationDiagnostics.Done,
            NothingToChange = ModerationDiagnostics.NothingToChange,
        };

    [Pure]
    private static ModuleScan Scanning(DiagnosticsScope scope, Seq<ChannelFinding> found) =>
        new(
            batch => Scanning(scope, found + batch.Bind(channel => Check(scope, channel))),
            () => Findings(scope.Layout, Result(scope, found))
        );

    /// <summary>The result in the report's terms: Check's section with Fix's plan, and Fix's "Still to do".</summary>
    [Pure]
    public static PartFindings Findings(GuildLayout layout, DiagnosticsResult result) =>
        new(Module.Moderation, result.Problems, result.Automatic)
        {
            Section = (plan, file) =>
                ModerationDiagnostics.ModuleSection(layout, result, plan, file),
            Still = (still, style) => ModerationDiagnostics.Section(result, still, style),
        };

    [Pure]
    public static DiagnosticsResult Analyze(
        GuildLayout layout,
        Option<RoleId> muteRole,
        DiagnosticsIgnoreList ignores
    )
    {
        var scope = Scope(layout, muteRole, ignores);
        return Result(scope, layout.Channels.Bind(channel => Check(scope, channel)));
    }

    [Pure]
    public static DiagnosticsScope Scope(
        GuildLayout layout,
        Option<RoleId> muteRole,
        DiagnosticsIgnoreList ignores
    )
    {
        var everyone = layout.Everyone.Id;
        var roles = layout.Roles.Filter(role => role.Id != everyone);
        var administrators = roles.Filter(IsAdministrator);
        var bots = roles.Filter(role => role.IsBotRole && !IsAdministrator(role));
        var ignored = roles.Filter(role =>
            ignores.Roles.Contains(role.Id) && !IsAdministrator(role) && !role.IsBotRole
        );
        var state = MuteRoleState.Of(muteRole, layout);
        var candidates = roles.Filter(role =>
            !IsAdministrator(role)
            && !role.IsBotRole
            && !ignores.Roles.Contains(role.Id)
            && !muteRole.Exists(mute => mute == role.Id)
        );
        var setup = Setup(layout.Bot, state);
        var checksBot =
            !layout.Bot.Permissions.HasPermission(DiscordPermission.Administrator)
            && !setup.Exists(finding => finding is GuildFinding.BotMissingManageRoles);

        return new DiagnosticsScope(
            layout,
            layout.Groups(),
            state,
            administrators,
            bots,
            ignored,
            toSet(ignores.Members),
            candidates,
            setup,
            checksBot,
            FixPlan.Of(layout, ModerationChanges.Of(layout, state))
        );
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
        return new DiagnosticsResult(
            scope.AdministratorRoles,
            scope.BotRoles,
            scope.IgnoredRoles,
            toSeq(scope.IgnoredMembers.OrderBy(member => member.Value)),
            missing.IsEmpty
                ? scope.Setup
                : scope.Setup.Add(new GuildFinding.BotMissingServerPermissions(missing)),
            channels
        )
        {
            AdminOnlyChannels = AdminOnlyChannels.Of(scope.Layout),
        };
    }

    /// <summary>
    ///     Each permission of <c>BotNeeds.Server</c> the bot lacks in the server, with the channels where it's wanted:
    ///     where Fix's plan left it out, where a finding asks for it, and the voice channels Fix can't edit without
    ///     Connect, for Connect and each bit of their lock set. A permission no channel wants isn't listed. Nothing for
    ///     an Administrator.
    /// </summary>
    [Pure]
    private static Seq<MissingPermission> MissingInServer(
        DiagnosticsScope scope,
        Seq<ChannelFinding> channels
    )
    {
        var bot = scope.Layout.Bot.Permissions;
        if (bot.HasPermission(DiscordPermission.Administrator))
            return [];

        Seq<(ChannelId Channel, DiscordPermission Permission)> wanted =
        [
            .. scope.Plan.Trimmed.Map(bit => (bit.Channel.Id, bit.Permission)),
            .. channels.Bind(finding =>
                Wanted(finding.Remedy).Map(permission => (finding.Channel.Id, permission))
            ),
            .. scope.Plan.Blocked.Bind(blocked =>
                Wanted(blocked.Remedy).Map(permission => (blocked.Channel.Id, permission))
            ),
            .. scope
                .Plan.Blocked.Filter(blocked =>
                    blocked.Remedy is Remedy.GrantIn(_, var permissions)
                    && permissions.Exists(bit => bit == DiscordPermission.Connect)
                )
                .Bind(blocked =>
                    toSeq(LockPermissions.SetFor(blocked.Channel.Type))
                        .Map(permission => (blocked.Channel.Id, permission))
                ),
        ];
        return toSeq(BotNeeds.Server)
            .Filter(permission => !bot.HasPermission(permission))
            .Map(permission => new MissingPermission(
                permission,
                scope
                    .Layout.Channels.Filter(channel =>
                        wanted.Exists(entry =>
                            entry.Channel == channel.Channel.Id && entry.Permission == permission
                        )
                    )
                    .Map(channel => channel.Channel)
            ))
            .Filter(missing => !missing.Channels.IsEmpty);
    }

    /// <summary>The permission a remedy asks the bot's role for, if it asks for one.</summary>
    [Pure]
    private static Seq<DiscordPermission> Wanted(Remedy remedy) =>
        remedy switch
        {
            Remedy.GrantInServer(_, var permission) => [permission],
            Remedy.GrantIn(_, var permissions) => permissions,
            Remedy.Automatic
            or Remedy.AllowOrIgnore
            or Remedy.ChooseAnotherChannel
            or Remedy.MoveBotAbove
            or Remedy.RemoveReward => [],
        };

    public const string NothingToChange =
        "Nothing to change: every channel already has what mutes and locks need.";

    /// <summary>Moderation's tags on the command's root span: the setup problems and the channels each action fails in.</summary>
    [Pure]
    public static Tags Tags(DiagnosticsResult result) =>
        Functional.Telemetry.Tags.Of(
            (ModerationTelemetry.DiagnosticsSetup, result.Setup.Count),
            (ModerationTelemetry.DiagnosticsMuteChannels, result.ChannelsAffected(Affects.Mutes)),
            (ModerationTelemetry.DiagnosticsLockChannels, result.ChannelsAffected(Affects.Locks))
        );

    /// <summary>Text, forum, voice, stage and media channels: those a muted member could post or speak in.</summary>
    [Pure]
    public static bool IsMuteChecked(DiscordChannelType type) =>
        type
            is DiscordChannelType.Text
                or DiscordChannelType.GuildForum
                or DiscordChannelType.Voice
                or DiscordChannelType.Stage
                or DiscordChannelType.GuildMedia;

    [Pure]
    private static bool IsLockable(DiscordChannelType type) =>
        IsLeakChecked(type) || type is DiscordChannelType.Category;

    /// <summary>The channels <c>/Lock</c> locks through @everyone's overwrite, but not categories.</summary>
    [Pure]
    private static bool IsLeakChecked(DiscordChannelType type) =>
        type
            is DiscordChannelType.Text
                or DiscordChannelType.GuildForum
                or DiscordChannelType.Voice
                or DiscordChannelType.Stage;

    [Pure]
    private static bool HasThreads(DiscordChannelType type) =>
        type
            is DiscordChannelType.Text
                or DiscordChannelType.GuildForum
                or DiscordChannelType.GuildMedia;

    [Pure]
    private static bool CanReply(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.Voice or DiscordChannelType.Stage;

    [Pure]
    private static Seq<GuildFinding> Setup(MemberSnapshot bot, MuteRoleState muteRole)
    {
        bool Has(DiscordPermission permission) =>
            bot.Permissions.HasPermission(DiscordPermission.Administrator)
            || bot.Permissions.HasPermission(permission);

        var role = muteRole switch
        {
            MuteRoleState.NotConfigured => Some<GuildFinding>(
                new GuildFinding.MuteRoleNotConfigured()
            ),
            MuteRoleState.Missing => Some<GuildFinding>(new GuildFinding.MuteRoleMissing()),
            MuteRoleState.Present => Option<GuildFinding>.None,
        };
        var rank =
            !Has(DiscordPermission.ManageRoles)
                ? Some<GuildFinding>(new GuildFinding.BotMissingManageRoles())
            : muteRole is MuteRoleState.Present(var present)
            && present.Position >= bot.TopRolePosition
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
    private static Seq<ChannelFinding> Mutes(
        DiagnosticsScope scope,
        ChannelLayout channel,
        DiscordPermissions set
    )
    {
        if (scope.MuteRole is not MuteRoleState.Present(var mute))
            return [];

        var guild = scope.Layout.Guild;
        var everyone = scope.Layout.Everyone.Permissions;
        var muted = EffectivePermissions.In(
            channel,
            guild,
            everyone | mute.Permissions,
            [mute.Id],
            None
        );
        if (muted.HasAnyPermission(set))
            return
            [
                new ChannelFinding.MuteRoleNotDenied(
                    channel.Channel,
                    BotRemedy(scope, channel, muted & set)
                ),
            ];

        var roles = scope.Candidates.Filter(role =>
            EffectivePermissions
                .In(
                    channel,
                    guild,
                    everyone | mute.Permissions | role.Permissions,
                    [mute.Id, role.Id],
                    None
                )
                .HasAnyPermission(set)
        );
        return Leaks(scope, channel, Affects.Mutes, roles, set);
    }

    /// <summary>The channel as the lock would leave it, then each role and member overwrite that still allows the set.</summary>
    [Pure]
    private static Seq<ChannelFinding> LockLeaks(
        DiagnosticsScope scope,
        ChannelLayout channel,
        DiscordPermissions set
    )
    {
        var locked = Locked(scope.Layout.Guild, channel, set);
        var everyone = scope.Layout.Everyone.Permissions;
        var roles = scope.Candidates.Filter(role =>
            EffectivePermissions
                .In(locked, scope.Layout.Guild, everyone | role.Permissions, [role.Id], None)
                .HasAnyPermission(set)
        );
        return Leaks(scope, channel, Affects.Locks, roles, set);
    }

    [Pure]
    private static Seq<ChannelFinding> Leaks(
        DiagnosticsScope scope,
        ChannelLayout channel,
        Affects affects,
        Seq<RoleSnapshot> roles,
        DiscordPermissions set
    )
    {
        var remedy = new Remedy.AllowOrIgnore(FixedAt(scope, channel));
        var members = channel.Overwrites.Choose(entry =>
            entry.Target is OverwriteTarget.Member(var user)
            && user != scope.Layout.Bot.User.Id
            && !scope.IgnoredMembers.Contains(user)
            && entry.Value.Allowed.HasAnyPermission(set)
            && !entry.Value.Denied.HasPermission(DiscordPermission.ViewChannel)
                ? Some((user, entry.Value.Allowed & set))
                : None
        );
        var allowing = roles.Map(role => (role, Allowed(channel, role.Id) & set));
        return (
                roles.IsEmpty
                    ? []
                    : [new ChannelFinding.RolesLeak(channel.Channel, affects, allowing, remedy)]
            )
            + (
                members.IsEmpty
                    ? []
                    : Seq<ChannelFinding>(
                        new ChannelFinding.MembersLeak(channel.Channel, affects, members, remedy)
                    )
            );
    }

    /// <summary>What the role's overwrite in the channel allows, or nothing without one.</summary>
    [Pure]
    private static DiscordPermissions Allowed(ChannelLayout channel, RoleId role) =>
        channel
            .Overwrites.Find(entry => entry.Target == new OverwriteTarget.Role(role))
            .Map(entry => entry.Value.Allowed)
            .IfNone(DiscordPermissions.None);

    /// <summary>
    ///     <c>/Lock</c>'s own rule for the channel and its threads, then whether the bot could still reply once the
    ///     channel is locked, asked only when it can lock it.
    /// </summary>
    [Pure]
    private static Seq<ChannelFinding> Bot(
        DiagnosticsScope scope,
        ChannelLayout channel,
        DiscordPermissions set
    )
    {
        var type = channel.Channel.Type;
        var bot = scope.Layout.Bot;
        var inTarget = EffectivePermissions.OfBot(scope.Layout, channel);
        var inParent = channel
            .Channel.Parent.Bind(scope.Groups.Categories.Find)
            .Map(parent => EffectivePermissions.OfBot(scope.Layout, parent));
        var allows = Overwrites.BotAllows(channel.Overwrites, bot);

        var cannotLock = IsLockable(type)
            ? LockPermissions.BotLacks(
                new LockTarget.Channel(channel.Channel, set),
                inTarget,
                bot.Permissions,
                inParent,
                allows
            )
            : None;
        var threads = HasThreads(type)
            ? LockPermissions.BotLacks(
                new LockTarget.Thread(channel.Channel),
                inTarget,
                bot.Permissions,
                inParent,
                allows
            )
            : None;
        var reply =
            CanReply(type) && cannotLock.IsNone
                ? _neededToReply.Find(permission =>
                    !EffectivePermissions
                        .OfBot(scope.Layout, Locked(scope.Layout.Guild, channel, set))
                        .HasPermission(permission)
                )
                : None;

        return cannotLock
                .Map(missing =>
                    new ChannelFinding.BotCannotLock(
                        channel.Channel,
                        missing,
                        LockRemedy(scope, channel, missing)
                    ).As()
                )
                .ToSeq()
            + threads
                .Map(missing =>
                    new ChannelFinding.BotCannotLockThreads(
                        channel.Channel,
                        missing,
                        BotRemedy(scope, channel, new DiscordPermissions(missing))
                    ).As()
                )
                .ToSeq()
            + reply
                .Map(missing =>
                    new ChannelFinding.CannotReplyWhenLocked(
                        channel.Channel,
                        missing,
                        BotRemedy(scope, channel, new DiscordPermissions(missing))
                    ).As()
                )
                .ToSeq();
    }

    /// <summary>
    ///     Whether <c>/Diagnostics Fix</c> could resolve a finding by writing <paramref name="needed" /> in the channel,
    ///     with every channel fixed with it: what <c>Remedies.ForBot</c> says, then, when the bot may not write one of
    ///     those bits there, the server grant for the first of them.
    /// </summary>
    [Pure]
    private static Remedy BotRemedy(
        DiagnosticsScope scope,
        ChannelLayout channel,
        DiscordPermissions needed
    )
    {
        var group = scope.Groups.For(channel);
        var remedy = Remedies.ForBot(
            group.Map(member => (member.Channel, EffectivePermissions.OfBot(scope.Layout, member)))
        );
        if (remedy is not Remedy.Automatic)
            return remedy;

        var writable = BotWrites.CanWriteAll(scope.Writable, group);
        return toSeq(needed)
            .Find(bit => !writable.HasPermission(bit))
            .Match(
                bit => new Remedy.GrantInServer(FixedAt(scope, channel), bit).As(),
                () => remedy
            );
    }

    [Pure]
    private static bool IsAdministrator(RoleSnapshot role) =>
        role.Permissions.HasPermission(DiscordPermission.Administrator);

    /// <summary>
    ///     <c>/Lock</c>'s missing permission: View Channel, Connect or Manage Roles as Fix's remedy; a lock bit only by
    ///     hand.
    /// </summary>
    [Pure]
    private static Remedy LockRemedy(
        DiagnosticsScope scope,
        ChannelLayout channel,
        DiscordPermission missing
    ) =>
        missing is DiscordPermission.ViewChannel or DiscordPermission.ManageRoles
        || (
            missing is DiscordPermission.Connect
            && !EffectivePermissions.OfBot(scope.Layout, channel).HasPermission(missing)
        )
            ? BotRemedy(scope, channel, DiscordPermissions.None)
            : new Remedy.GrantInServer(FixedAt(scope, channel), missing);

    /// <summary>The channel with the lock's change to @everyone's overwrite.</summary>
    [Pure]
    private static ChannelLayout Locked(
        GuildId guild,
        ChannelLayout channel,
        DiscordPermissions set
    )
    {
        var everyone = new OverwriteTarget.Role(new RoleId(guild.Value));
        var locked = LockPermissions.Locked(Overwrites.Everyone(channel.Overwrites, guild), set);
        return channel with
        {
            Overwrites = channel
                .Overwrites.Filter(entry => entry.Target != everyone)
                .Add(new OverwriteSnapshot(everyone, locked)),
        };
    }

    /// <summary>Where the channel's overwrites are fixed: its category when it's synced with one.</summary>
    [Pure]
    private static ChannelId FixedAt(DiagnosticsScope scope, ChannelLayout channel) =>
        scope.Groups.For(channel).Head.Map(head => head.Channel.Id).IfNone(channel.Channel.Id);

    /// <summary>The channels <see cref="Preventive" /> counts.</summary>
    [Pure]
    public static Seq<ChannelId> PreventiveChannels(FixPlan plan, DiagnosticsResult result)
    {
        var leaking = toSet(
            result
                .Channels.Filter(finding => finding is ChannelFinding.MuteRoleNotDenied)
                .Map(finding => finding.Channel.Id)
        );
        return plan
            .Edits.Filter(edit =>
                edit.Purposes.Contains(ModerationFixReasons.MuteRoleDeny)
                && IsMuteChecked(edit.Channel.Type)
                && !leaking.Contains(edit.Channel.Id)
            )
            .Map(edit => edit.Channel.Id)
            .Distinct();
    }

    /// <summary>
    ///     The places Fix can't change, by what the moderators must grant first: the fix line, then each channel with
    ///     the bot's role and the permissions under it.
    /// </summary>
    [Pure]
    private static string BlockedSection(FixPlan plan, TextStyle style)
    {
        if (plan.Blocked.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading("Fix can't change these channels"));
        foreach (var byRemedy in plan.Blocked.GroupBy(blocked => FixKey(blocked.Remedy)))
        {
            var blocked = toSeq(
                toSeq(byRemedy).GroupBy(entry => entry.FixedAt).SelectMany(group => group)
            );
            var line = blocked
                .Head.Map(entry => GrantLine(entry.Remedy, style))
                .IfNone(string.Empty);
            text.Append(line).Append("\n\n");
            text.Append(
                    ManualSteps.Nested(
                        blocked.Map(entry => new NestedChannel(
                            SyncedWhere(entry.Channel, Some(entry.FixedAt), style),
                            BotTargets(entry.Remedy, style)
                        ))
                    )
                )
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    ///     What Fix would change, by what each change is for: "block muted members from posting in 7 channels" (and in
    ///     how many of them they already can't, when that's some but not all), "make sure I can lock 15 channels and
    ///     still reply in them once they're locked".
    /// </summary>
    [Pure]
    private static Seq<string> Changes(DiagnosticsResult result, FixPlan plan)
    {
        var mute = plan.ChannelsFor(ModerationFixReasons.MuteRoleDeny);
        var bot = plan.ChannelsFor(ModerationFixReasons.BotOverwrite);
        var already = ModerationDiagnostics.Preventive(plan, result);
        var block =
            $"block muted members from posting in {DiagnosticsEmbeds.Count(mute, "channel")}"
            + (
                already > 0 && already < mute
                    ? $" (in {already} of them they already can't, and this keeps it that way if permissions change "
                        + "later)"
                    : string.Empty
            );
        var which =
            bot == plan.Channels && bot == 2 ? "both channels"
            : bot == plan.Channels && bot > 2 ? $"all {bot} channels"
            : DiagnosticsEmbeds.Count(bot, "channel");
        var lockable =
            bot == 1
                ? "make sure I can lock 1 channel and still reply in it once it's locked"
                : $"make sure I can lock {which} and still reply in them once they're locked";
        return Seq(mute > 0 ? Some(block) : None, bot > 0 ? Some(lockable) : Option<string>.None)
            .Somes();
    }

    /// <summary>What's particular to one channel: the roles, the members, or the permission.</summary>
    [Pure]
    private static string Detail(ChannelFinding finding, TextStyle style) =>
        finding switch
        {
            ChannelFinding.MuteRoleNotDenied => string.Empty,
            ChannelFinding.RolesLeak(_, _, var roles, _) =>
                $": {string.Join(", ", roles.Map(entry => style.Role(entry.Role)))}",
            ChannelFinding.MembersLeak(_, _, var members, _) =>
                $": {string.Join(", ", members.Map(entry => style.Member(entry.Member)))}",
            ChannelFinding.BotCannotLock(_, var missing, _) =>
                $": needs {PermissionNames.Of(missing)}",
            ChannelFinding.BotCannotLockThreads(_, var missing, _) =>
                $": needs {PermissionNames.Of(missing)}",
            ChannelFinding.CannotReplyWhenLocked(_, var missing, _) =>
                $": would lose {PermissionNames.Of(missing)}",
        };

    /// <summary>
    ///     Fix's reply's lines for Moderation's writes that succeeded: "blocked muted members from posting in 3
    ///     channels", "made sure I can lock all 12 channels and still reply in them once they're locked".
    /// </summary>
    [Pure]
    public static Seq<string> Done(FixOutcome outcome)
    {
        var mute = outcome.DoneFor(ModerationFixReasons.MuteRoleDeny).Count;
        var bot = outcome.DoneFor(ModerationFixReasons.BotOverwrite).Count;
        var which =
            bot == outcome.ChannelsChanged && bot == 2 ? "both channels"
            : bot == outcome.ChannelsChanged && bot > 2 ? $"all {bot} channels"
            : DiagnosticsEmbeds.Count(bot, "channel");
        var lockable =
            bot == 1
                ? "made sure I can lock 1 channel and still reply in it once it's locked"
                : $"made sure I can lock {which} and still reply in them once they're locked";
        return Seq(
                mute > 0
                    ? Some(
                        $"blocked muted members from posting in {DiagnosticsEmbeds.Count(mute, "channel")}"
                    )
                    : None,
                bot > 0 ? Some(lockable) : Option<string>.None
            )
            .Somes();
    }

    /// <summary>
    ///     The channels of a group. Fixed by hand: a list item each, with its roles or members under it and their
    ///     permissions under those. Otherwise a list item each when they carry details (a permission), or a table three
    ///     wide. A channel fixed at its category says so.
    /// </summary>
    [Pure]
    private static string Entries(Seq<ChannelFinding> findings, TextStyle style)
    {
        if (findings.Exists(finding => finding.Remedy is not Remedy.Automatic))
            return ManualSteps.Nested(
                findings.Map(finding => new NestedChannel(
                    SyncedWhere(finding.Channel, FixedAtOf(finding.Remedy), style),
                    Targets(finding, style)
                ))
            );

        var entries = findings.Map(finding =>
            (Name: Where(finding, style), Detail: Detail(finding, style))
        );
        return entries.Exists(entry => entry.Detail.Length > 0)
            ? string.Concat(entries.Map(entry => $"- {entry.Name}{entry.Detail}\n"))
            : MarkdownText.Table(entries.Map(entry => entry.Name), 3);
    }

    /// <summary>The roles or members a by-hand finding changes, each with its permissions; the bot's role otherwise.</summary>
    [Pure]
    private static Seq<NestedTarget> Targets(ChannelFinding finding, TextStyle style) =>
        finding switch
        {
            ChannelFinding.RolesLeak(_, _, var roles, _) => roles.Map(entry => new NestedTarget(
                style.Role(entry.Role),
                PermissionNames.In(entry.Allows)
            )),
            ChannelFinding.MembersLeak(_, _, var members, _) => members.Map(
                entry => new NestedTarget(
                    style.Member(entry.Member),
                    PermissionNames.In(entry.Allows)
                )
            ),
            ChannelFinding.MuteRoleNotDenied
            or ChannelFinding.BotCannotLock
            or ChannelFinding.BotCannotLockThreads
            or ChannelFinding.CannotReplyWhenLocked => BotTargets(finding.Remedy, style),
        };

    /// <summary>The bot's role with what it must be given, for a fix that grants it something.</summary>
    [Pure]
    private static Seq<NestedTarget> BotTargets(Remedy remedy, TextStyle style) =>
        remedy switch
        {
            Remedy.GrantIn(_, var permissions) => [new NestedTarget(style.MyRole, permissions)],
            Remedy.GrantInServer(_, var permission) =>
            [
                new NestedTarget(style.MyRole, [permission]),
            ],
            Remedy.Automatic
            or Remedy.AllowOrIgnore
            or Remedy.ChooseAnotherChannel
            or Remedy.MoveBotAbove
            or Remedy.RemoveReward => [],
        };

    /// <summary>"#event-chat (synced: change it in #Events)" for a channel changed at its category, else its name.</summary>
    [Pure]
    private static string SyncedWhere(
        ChannelSnapshot channel,
        Option<ChannelId> fixedAt,
        TextStyle style
    ) =>
        DiagnosticsEmbeds.Named(channel, style)
        + fixedAt
            .Filter(where => where != channel.Id)
            .Match(where => $" (synced: change it in {style.Channel(where)})", () => string.Empty);

    /// <summary>What a group of findings shares in its fix: automatic, a permission to grant, or an allow to remove.</summary>
    [Pure]
    private static string FixKey(Remedy remedy) =>
        remedy switch
        {
            Remedy.Automatic => "automatic",
            Remedy.GrantIn => "grant",
            Remedy.GrantInServer(_, var permission) => $"server {permission}",
            Remedy.AllowOrIgnore => "allow",
            Remedy.ChooseAnotherChannel or Remedy.MoveBotAbove or Remedy.RemoveReward =>
                throw new UnreachableException($"Unhandled remedy {remedy}."),
        };

    /// <summary>The fix line for a group of findings, worded for every channel listed under it.</summary>
    [Pure]
    public static string FixLine(Remedy remedy, FindingKind kind, TextStyle style) =>
        remedy switch
        {
            Remedy.Automatic =>
                $"{style.Italic("Fix automatically:")} run {style.Code("/Diagnostics Fix")}.",
            Remedy.GrantIn or Remedy.GrantInServer => GrantLine(remedy, style),
            Remedy.AllowOrIgnore => kind
                is FindingKind.MembersLeakWhenMuted
                    or FindingKind.MembersLeakWhenLocked
                ? $"{style.Italic("Fix by hand:")} {ManualSteps.Clear("each channel listed", "each member named", style)}. "
                    + $"If a member should keep posting {When(kind)}, ignore them instead with "
                    + $"{style.Code("/Diagnostics Ignore")}."
                : $"{style.Italic("Fix by hand:")} {ManualSteps.Clear("each channel listed", "each role named", style)}. "
                    + $"If a role should keep posting {When(kind)}, ignore it instead with "
                    + $"{style.Code("/Diagnostics Ignore")}.",
            Remedy.ChooseAnotherChannel or Remedy.MoveBotAbove or Remedy.RemoveReward =>
                throw new UnreachableException($"Unhandled remedy {remedy}."),
        };

    /// <summary>"while muted" or "once the channel is locked".</summary>
    [Pure]
    private static string When(FindingKind kind) =>
        kind is FindingKind.RolesLeakWhenMuted or FindingKind.MembersLeakWhenMuted
            ? "while muted"
            : "once the channel is locked";

    /// <summary>The fix line for channels where the bot's role must be given something, worded for every channel listed.</summary>
    [Pure]
    private static string GrantLine(Remedy remedy, TextStyle style) =>
        remedy switch
        {
            Remedy.GrantInServer(_, var permission) =>
                $"{style.Italic("Fix by hand:")} {ManualSteps.InServer([permission], style)}, which covers every "
                    + $"channel; or {ManualSteps.Grant("each channel listed", [DiscordPermission.ManageRoles], style)}.",
            Remedy.GrantIn =>
                $"{style.Italic("Fix by hand:")} {ManualSteps.Grant("each channel listed", "each permission named", style)}.",
            Remedy.Automatic
            or Remedy.AllowOrIgnore
            or Remedy.ChooseAnotherChannel
            or Remedy.MoveBotAbove
            or Remedy.RemoveReward => throw new UnreachableException(
                $"A {remedy.GetType().Name} doesn't grant the bot anything."
            ),
        };

    /// <summary>
    ///     The mute role's deny on channels a muted member could post in but where nobody muted can post today, which
    ///     Fix adds.
    /// </summary>
    [Pure]
    public static int Preventive(FixPlan plan, DiagnosticsResult result) =>
        PreventiveChannels(plan, result).Count;

    /// <summary>
    ///     The attached report's findings for one action, by issue: each kind with its channel count, then its channels
    ///     grouped by how they're fixed.
    /// </summary>
    [Pure]
    private static string IssueSection(DiagnosticsResult result, Affects affects, TextStyle style)
    {
        var findings = result.Channels.Filter(finding => finding.Affects == affects);
        if (findings.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading($"{affects} may not work"));
        foreach (var kind in Enum.GetValues<FindingKind>())
        {
            var ofKind = findings.Filter(finding => finding.Kind == kind);
            if (ofKind.IsEmpty)
                continue;

            var channels = ofKind.Map(finding => finding.Channel.Id).Distinct().Count;
            text.Append(
                $"{style.Bold(Title(kind))} ({DiagnosticsEmbeds.Count(channels, "channel")})\n\n"
            );
            foreach (var group in ofKind.GroupBy(finding => FixKey(finding.Remedy)))
            {
                var grouped = toSeq(group);
                text.Append(
                        FixLine(
                            grouped
                                .Head.Map(finding => finding.Remedy)
                                .IfNone(new Remedy.Automatic()),
                            kind,
                            style
                        )
                    )
                    .Append("\n\n");
                text.Append(Entries(grouped, style)).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>The section for the embed and for the file, naming no member but the bot in the file.</summary>
    [Pure]
    public static ModuleDiagnosis ModuleSection(
        GuildLayout layout,
        DiagnosticsResult result,
        FixPlan plan
    ) => ModuleSection(layout, result, plan, TextStyle.File(layout));

    /// <summary>The section for the embed and for the file, in the file's <paramref name="file" /> style.</summary>
    [Pure]
    public static ModuleDiagnosis ModuleSection(
        GuildLayout layout,
        DiagnosticsResult result,
        FixPlan plan,
        TextStyle file
    ) => new(Section(result, plan, TextStyle.MarkdownIn(layout)), Section(result, plan, file));

    /// <summary>What Fix would change, by purpose, each with the places it would change.</summary>
    [Pure]
    private static string PlanSection(DiagnosticsResult result, FixPlan plan, TextStyle style)
    {
        if (plan.Edits.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(
            DiagnosticsEmbeds.Heading("What /Diagnostics Fix would change")
        );
        foreach (
            var purpose in Seq(ModerationFixReasons.MuteRoleDeny, ModerationFixReasons.BotOverwrite)
        )
        {
            var edits = plan.Edits.Filter(edit => edit.Purposes.Contains(purpose));
            if (edits.IsEmpty)
                continue;

            text.Append(
                $"{style.Bold(purpose.Heading)} ({DiagnosticsEmbeds.Count(plan.ChannelsFor(purpose), "channel")})\n\n"
            );
            text.Append(DiagnosticsEmbeds.Lines(edits, style)).Append('\n');
            var preventive = ModerationDiagnostics.Preventive(plan, result);
            if (purpose == ModerationFixReasons.MuteRoleDeny && preventive > 0)
                text.Append(
                    $"In {preventive} of these, muted members already can't post; the deny keeps it that way if "
                        + "permissions change later.\n\n"
                );
        }

        return text.ToString();
    }

    [Pure]
    public static DiagnosticsSection Section(
        DiagnosticsResult result,
        FixPlan plan,
        TextStyle style
    )
    {
        return new DiagnosticsSection(
            Settings.Enums.Module.Moderation,
            result.Problems,
            result.Automatic,
            result.Setup.Map(finding => DiagnosticsTelemetry.KindOf(finding.Kind))
                + result.Channels.Map(finding => DiagnosticsTelemetry.KindOf(finding.Kind)),
            ModerationDiagnosticsEmbeds.Summary(result, style),
            ServerSection(result, style)
                + IssueSection(result, Affects.Mutes, style)
                + IssueSection(result, Affects.Locks, style)
                + PlanSection(result, plan, style)
                + BlockedSection(plan, style)
        )
        {
            FixChanges = Changes(result, plan),
            Tags = ModerationDiagnostics.Tags(result),
        };
    }

    /// <summary>The attached report's list of each permission the bot's role lacks, with the channels that want it.</summary>
    [Pure]
    private static string ServerSection(DiagnosticsResult result, TextStyle style)
    {
        var missing = result
            .Setup.Choose(finding =>
                finding is GuildFinding.BotMissingServerPermissions(var entries)
                    ? Some(entries)
                    : None
            )
            .Bind(entries => entries);
        if (missing.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading("Permissions my role is missing"));
        text.Append(
            $"{style.Italic("Fix by hand:")} {ManualSteps.InServer("each permission below", style)}, which "
                + $"covers every channel; or {ManualSteps.Grant("each channel listed", [DiscordPermission.ManageRoles], style)}."
                + "\n\n"
        );
        foreach (var entry in missing)
        {
            text.Append(
                $"{style.Bold(PermissionNames.Of(entry.Permission))} ({ModerationDiagnosticsEmbeds.ChannelCount(entry.Channels)})\n\n"
            );
            text.Append(
                    MarkdownText.Table(
                        entry.Channels.Map(channel => DiagnosticsEmbeds.Named(channel, style)),
                        3
                    )
                )
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A kind of finding as the attached report heads it.</summary>
    [Pure]
    public static string Title(FindingKind kind) =>
        kind switch
        {
            FindingKind.MuteRoleNotDenied => "The mute role doesn't stop muted members posting",
            FindingKind.RolesLeakWhenMuted => "Roles can still post while muted",
            FindingKind.MembersLeakWhenMuted =>
                "Members' own permissions let them post while muted",
            FindingKind.BotCannotLock => "I can't lock these channels",
            FindingKind.BotCannotLockThreads => "I can't lock threads in these channels",
            FindingKind.CannotReplyWhenLocked =>
                "I couldn't reply in these channels once they're locked",
            FindingKind.RolesLeakWhenLocked =>
                "Roles can still post once these channels are locked",
            FindingKind.MembersLeakWhenLocked =>
                "Members' own permissions let them post once these channels are locked",
            _ => throw new UnreachableException($"Unhandled finding kind {kind}."),
        };

    [Pure]
    private static string Where(ChannelFinding finding, TextStyle style) =>
        DiagnosticsEmbeds.Named(finding.Channel, style)
        + FixedAtOf(finding.Remedy)
            .Filter(where => where != finding.Channel.Id)
            .Match(where => $" (fixed at {style.Channel(where)})", () => string.Empty);

    /// <summary>Where a by-hand fix is made: the channel, or the category it's synced with.</summary>
    [Pure]
    private static Option<ChannelId> FixedAtOf(Remedy remedy) =>
        remedy switch
        {
            Remedy.GrantIn(var where, _) => Some(where),
            Remedy.GrantInServer(var where, _) => Some(where),
            Remedy.AllowOrIgnore(var where) => Some(where),
            Remedy.Automatic
            or Remedy.ChooseAnotherChannel
            or Remedy.MoveBotAbove
            or Remedy.RemoveReward => Option<ChannelId>.None,
        };
}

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
    FixPlan Plan
)
{
    /// <summary>The layout as the plan's category edits leave it, which says what the bot may write elsewhere.</summary>
    public GuildLayout Writable { get; } = Plan.CategoriesApplied(Layout);
}
