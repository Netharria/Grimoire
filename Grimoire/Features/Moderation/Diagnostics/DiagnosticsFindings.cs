// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>The configured mute role, as the guild has it now.</summary>
public abstract record MuteRoleState
{
    private MuteRoleState()
    {
    }

    /// <summary>No mute role is set.</summary>
    public sealed record NotConfigured : MuteRoleState;

    /// <summary>A mute role is set, but Discord no longer has it.</summary>
    public sealed record Missing(RoleId Id) : MuteRoleState;

    public sealed record Present(RoleSnapshot Role) : MuteRoleState;

    [Pure]
    public static MuteRoleState Of(Option<RoleId> setting, GuildLayout layout) =>
        setting.Match(
            Some: id => layout.Roles.Find(role => role.Id == id).Match(
                Some: MuteRoleState (role) => new Present(role),
                None: () => new Missing(id)),
            None: () => new NotConfigured());
}

/// <summary>A server-wide setup problem.</summary>
public abstract record GuildFinding
{
    private GuildFinding()
    {
    }

    public sealed record MuteRoleNotConfigured : GuildFinding;

    public sealed record MuteRoleMissing : GuildFinding;

    public sealed record BotMissingManageRoles : GuildFinding;

    public sealed record MuteRoleAboveBot : GuildFinding;

    public sealed record BotMissingManageChannels : GuildFinding;

    /// <summary>
    ///     The bot isn't an Administrator and its server permissions lack some of <c>BotNeeds.Server</c>, each listed
    ///     with the channels where mutes or locks fall short for want of it.
    /// </summary>
    public sealed record BotMissingServerPermissions(Seq<MissingPermission> Missing) : GuildFinding;

    /// <summary>The problem's kind, as the counter names it.</summary>
    public SetupKind Kind => this switch
    {
        MuteRoleNotConfigured => SetupKind.MuteRoleNotConfigured,
        MuteRoleMissing => SetupKind.MuteRoleMissing,
        BotMissingManageRoles => SetupKind.BotMissingManageRoles,
        MuteRoleAboveBot => SetupKind.MuteRoleAboveBot,
        BotMissingManageChannels => SetupKind.BotMissingManageChannels,
        BotMissingServerPermissions => SetupKind.BotMissingServerPermissions,
        _ => throw new UnreachableException($"Unhandled setup finding {this}.")
    };
}

/// <summary>A kind of setup problem, for the counter.</summary>
public enum SetupKind
{
    MuteRoleNotConfigured,
    MuteRoleMissing,
    BotMissingManageRoles,
    MuteRoleAboveBot,
    BotMissingManageChannels,
    BotMissingServerPermissions
}

/// <summary>A server permission the bot lacks, and the channels where mutes or locks fall short for want of it.</summary>
public sealed record MissingPermission(DiscordPermission Permission, Seq<ChannelSnapshot> Channels);

/// <summary>Which moderation action a channel finding stops working.</summary>
public enum Affects
{
    Mutes,
    Locks
}

/// <summary>Why mutes or locks may not work in one channel, and what resolves it. Each case holds what it's about.</summary>
public abstract record ChannelFinding
{
    private ChannelFinding(ChannelSnapshot channel, Affects affects, Remedy remedy)
    {
        this.Channel = channel;
        this.Affects = affects;
        this.Remedy = remedy;
    }

    public ChannelSnapshot Channel { get; }
    public Affects Affects { get; }
    public Remedy Remedy { get; }

    /// <summary>A member holding only the mute role can still post or speak in the channel.</summary>
    public sealed record MuteRoleNotDenied(ChannelSnapshot Channel, Remedy Remedy)
        : ChannelFinding(Channel, Affects.Mutes, Remedy);

    /// <summary>Members with these roles can still post or speak, while muted or once the channel is locked.</summary>
    public sealed record RolesLeak(ChannelSnapshot Channel, Affects Affects, Seq<RoleSnapshot> Roles, Remedy Remedy)
        : ChannelFinding(Channel, Affects, Remedy);

    /// <summary>These members' own overwrites let them post or speak, while muted or once the channel is locked.</summary>
    public sealed record MembersLeak(ChannelSnapshot Channel, Affects Affects, Seq<UserId> Members, Remedy Remedy)
        : ChannelFinding(Channel, Affects, Remedy);

    /// <summary><c>/Lock</c> would refuse the channel: the bot lacks <paramref name="Missing" /> there.</summary>
    public sealed record BotCannotLock(ChannelSnapshot Channel, DiscordPermission Missing, Remedy Remedy)
        : ChannelFinding(Channel, Affects.Locks, Remedy);

    /// <summary><c>/Lock</c> would refuse the channel's threads: the bot lacks <paramref name="Missing" /> there.</summary>
    public sealed record BotCannotLockThreads(ChannelSnapshot Channel, DiscordPermission Missing, Remedy Remedy)
        : ChannelFinding(Channel, Affects.Locks, Remedy);

    /// <summary>Once the channel is locked, the bot would lack <paramref name="Missing" /> there, so it couldn't reply.</summary>
    public sealed record CannotReplyWhenLocked(ChannelSnapshot Channel, DiscordPermission Missing, Remedy Remedy)
        : ChannelFinding(Channel, Affects.Locks, Remedy);

    /// <summary>The finding's kind, as the counter and the summary name it.</summary>
    public FindingKind Kind => this switch
    {
        MuteRoleNotDenied => FindingKind.MuteRoleNotDenied,
        RolesLeak { Affects: Affects.Mutes } => FindingKind.RolesLeakWhenMuted,
        RolesLeak => FindingKind.RolesLeakWhenLocked,
        MembersLeak { Affects: Affects.Mutes } => FindingKind.MembersLeakWhenMuted,
        MembersLeak => FindingKind.MembersLeakWhenLocked,
        BotCannotLock => FindingKind.BotCannotLock,
        BotCannotLockThreads => FindingKind.BotCannotLockThreads,
        CannotReplyWhenLocked => FindingKind.CannotReplyWhenLocked,
        _ => throw new UnreachableException($"Unhandled channel finding {this}.")
    };
}

/// <summary>A kind of channel finding, in the order the summary lists them: mutes, then locks.</summary>
public enum FindingKind
{
    MuteRoleNotDenied,
    RolesLeakWhenMuted,
    MembersLeakWhenMuted,
    BotCannotLock,
    BotCannotLockThreads,
    CannotReplyWhenLocked,
    RolesLeakWhenLocked,
    MembersLeakWhenLocked
}

/// <summary>What the diagnostics found, and the roles and members they left out.</summary>
/// <param name="AdministratorRoles">Roles with Administrator, which ignores channel permissions: left out.</param>
/// <param name="BotRoles">Bot integrations' roles, this bot's included: left out.</param>
/// <param name="IgnoredRoles">Roles left out because the moderators asked; deleted roles aren't listed.</param>
/// <param name="IgnoredMembers">Members whose own overwrites are left out because the moderators asked.</param>
public sealed record DiagnosticsResult(
    Seq<RoleSnapshot> AdministratorRoles,
    Seq<RoleSnapshot> BotRoles,
    Seq<RoleSnapshot> IgnoredRoles,
    Seq<UserId> IgnoredMembers,
    Seq<GuildFinding> Setup,
    Seq<ChannelFinding> Channels)
{
    /// <summary>Nothing checked: Moderation is off.</summary>
    public static DiagnosticsResult Empty { get; } = new([], [], [], [], [], []);

    public bool HasFindings => !this.Setup.IsEmpty || !this.Channels.IsEmpty;

    /// <summary>Every problem: the setup problems and the channel findings.</summary>
    public int Problems => this.Setup.Count + this.Channels.Count;

    /// <summary>The channel findings <c>/Diagnostics Fix</c> can resolve.</summary>
    public int Automatic => this.Channels.Count(finding => finding.Remedy is Remedy.Automatic);

    /// <summary>The distinct channels where <paramref name="affects" /> may not work.</summary>
    [Pure]
    public int ChannelsAffected(Affects affects) =>
        this.Channels.Filter(finding => finding.Affects == affects).Map(finding => finding.Channel.Id).Distinct().Count;
}
