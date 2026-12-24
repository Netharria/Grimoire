// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     A sin to record: what happened, with no id yet. Only the database makes a <see cref="Sin" />, by inserting this.
///     The factories return it directly.
/// </summary>
public sealed record NewSin
{
    private NewSin(
        SinType type,
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        Option<ModerationReason> reason
    )
    {
        this.Type = type;
        this.Actor = actor;
        this.User = user;
        this.Guild = guild;
        this.At = StoredTime.Of(at);
        this.Reason = reason;
    }

    public SinType Type { get; }
    public ModerationActor Actor { get; }
    public UserId User { get; }
    public GuildId Guild { get; }

    /// <summary>Truncated to microseconds, as Postgres stores it. Part of the reason's key.</summary>
    public DateTimeOffset At { get; }

    /// <summary>The reason it starts with, if any, recorded as given by <see cref="Actor" />.</summary>
    public Option<ModerationReason> Reason { get; }

    /// <summary>A warn always has a reason.</summary>
    public static NewSin Warn(
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        ModerationReason reason
    ) => new(SinType.Warn, actor, user, guild, at, reason);

    public static NewSin Mute(
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        Option<ModerationReason> reason
    ) => new(SinType.Mute, actor, user, guild, at, reason);

    public static NewSin Ban(
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        Option<ModerationReason> reason
    ) => new(SinType.Ban, actor, user, guild, at, reason);

    public static NewSin Kick(
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        Option<ModerationReason> reason
    ) => new(SinType.Kick, actor, user, guild, at, reason);
}

public enum SinType
{
    Warn,
    Mute,
    Ban,
    Kick,
}

/// <summary>
///     A recorded sin as the database holds it now: its newest reason, and its pardon if it has one. Only built from a
///     row, so it always has its id; a new sin is a <see cref="NewSin" />.
/// </summary>
public sealed record Sin(
    SinId Id,
    SinType Type,
    UserId User,
    GuildId Guild,
    ModerationActor Actor,
    DateTimeOffset At,
    Option<ModerationReason> Reason,
    Option<SinPardon> Pardon
);

/// <summary>
///     A sin's pardon: who pardoned it and when are the first pardon's and never change; the reason is the newest one.
///     Some stored pardons have no reason.
/// </summary>
public sealed record SinPardon(ModeratorId By, DateTimeOffset At, Option<ModerationReason> Reason);
