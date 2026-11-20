// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

public enum SinType
{
    Warn,
    Mute,
    Ban,
    Kick
}

/// <summary>
///     A recorded sin. Only the database makes one (DD-4): new sins are recorded as a <see cref="NewSin" />, which
///     gets its id from the insert. The <c>For…</c> factories are a bridge for the unported EF callers (3.3, 3.4, 3.7).
/// </summary>
[UsedImplicitly]
public sealed record Sin
{
    // EF Core sets this via field access after INSERT for the PostgreSQL bigserial identity.
    public SinId Id { get; init; }

    public required ModerationActor Actor { get; init; }
    public required DateTimeOffset SinOn { get; init; }
    public required SinType SinType { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }

    public Pardon? Pardon { get; init; }
    public ICollection<PublishedMessage> PublishMessages { get; init; } = [];
    public ICollection<SinReasonHistory> ReasonHistory { get; init; } = [];

    [Obsolete("Bridge for the unported EF callers; record a NewSin through SinSql.Insert instead (spec 3.2).")]
    public static Sin ForMute(
        ModerationActor actor, UserId userId, GuildId guildId, DateTimeOffset occurredAt, ModerationReason? reason = null)
        => Create(SinType.Mute, actor, userId, guildId, occurredAt, reason);

    [Obsolete("Bridge for the unported EF callers; record a NewSin through SinSql.Insert instead (spec 3.2).")]
    public static Sin ForBan(
        ModerationActor actor, UserId userId, GuildId guildId, DateTimeOffset occurredAt, ModerationReason? reason = null)
        => Create(SinType.Ban, actor, userId, guildId, occurredAt, reason);

    [Obsolete("Bridge for the unported EF callers; record a NewSin through SinSql.Insert instead (spec 3.2).")]
    public static Sin ForKick(
        ModerationActor actor, UserId userId, GuildId guildId, DateTimeOffset occurredAt, ModerationReason? reason = null)
        => Create(SinType.Kick, actor, userId, guildId, occurredAt, reason);

    /// <param name="reason">The reason it starts with, if any, recorded as given by <paramref name="actor" />.</param>
    private static Sin Create(
        SinType type, ModerationActor actor, UserId userId, GuildId guildId, DateTimeOffset occurredAt,
        ModerationReason? reason)
        => new Sin
        {
            Actor = actor,
            SinType = type,
            UserId = userId,
            GuildId = guildId,
            SinOn = occurredAt,
            // The sin's id is assigned on save; EF sets the history's from the navigation.
            ReasonHistory = reason is { } given
                ? [new SinReasonHistory { SinId = default, Reason = given, Actor = actor, SetAt = occurredAt }]
                : []
        };
}


/// <summary>
///     A sin to record: what happened, with no id yet. Only the database makes a <see cref="Sin" />, by inserting this
///     (DD-4). Total: every combination is a valid sin, so the factories return it directly (TD-5).
/// </summary>
public sealed record NewSin
{
    private NewSin(SinType type, ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at,
        Option<ModerationReason> reason)
    {
        this.Type = type;
        this.Actor = actor;
        this.User = user;
        this.Guild = guild;
        this.At = at.AddTicks(-(at.UtcTicks % TimeSpan.TicksPerMicrosecond));
        this.Reason = reason;
    }

    public SinType Type { get; }
    public ModerationActor Actor { get; }
    public UserId User { get; }
    public GuildId Guild { get; }

    /// <summary>Truncated to microseconds, as Postgres stores it, since it's part of the reason's key.</summary>
    public DateTimeOffset At { get; }

    /// <summary>The reason it starts with, if any, recorded as given by <see cref="Actor" />.</summary>
    public Option<ModerationReason> Reason { get; }

    /// <summary>A warn always has a reason (C10), so the parameter isn't optional.</summary>
    public static NewSin Warn(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at,
        ModerationReason reason)
        => new(SinType.Warn, actor, user, guild, at, reason);

    public static NewSin Mute(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at,
        Option<ModerationReason> reason)
        => new(SinType.Mute, actor, user, guild, at, reason);

    public static NewSin Ban(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at,
        Option<ModerationReason> reason)
        => new(SinType.Ban, actor, user, guild, at, reason);

    public static NewSin Kick(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at,
        Option<ModerationReason> reason)
        => new(SinType.Kick, actor, user, guild, at, reason);
}
