// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain;

/// <summary>
///     A stored mute: one row per mute, which moves through <see cref="ItemState" /> (TD-1, spec 2.2). Its key is its
///     sin: every mute comes from exactly one.
/// </summary>
/// <param name="SetBy">Who set it: a moderator, or the system for the spam filter's mutes (spec 3.7, defect 28).</param>
/// <param name="MuteRoleId">
///     The role given to the member, so it is the one taken off again even if the server's mute role has changed since.
///     Empty when it wasn't known (a legacy mute): the expiry then uses the server's current role.
/// </param>
public sealed record Mute(
    GuildId GuildId,
    UserId UserId,
    SinId SinId,
    RoleId? MuteRoleId,
    ModerationActor SetBy,
    DateTimeOffset SetAt,
    DateTimeOffset EndTime,
    ItemState State)
{
    /// <summary>The outbox's progress on it (TD-4, spec 3.4). None for a mute nothing has had to retry.</summary>
    public OutboxRetry Retry { get; init; } = OutboxRetry.None;

    public bool InForce => this.State.InForce;

    public Fin<Mute> Activate(DateTimeOffset at) => this.State.Activate(at).Map(state => this with { State = state });

    public Fin<Mute> Expire(DateTimeOffset at) => this.State.Expire(at).Map(state => this with { State = state });

    public Fin<Mute> Remove(ModeratorId by, ModerationReason? reason, DateTimeOffset at)
        => this.State.Remove(by, reason, at).Map(state => this with { State = state });
}

/// <summary>
///     What a mute is about to be: everything but its sin, which the insert gives it (DD-4, spec 3.4 section 3.3).
///     The set time is held as Postgres stores it, to the microsecond, so the code's value equals the stored one.
/// </summary>
public sealed record MuteOrder
{
    public MuteOrder(GuildId guild, UserId user, ModerationActor setBy, DateTimeOffset setAt, ModerationDuration duration,
        RoleId muteRole)
    {
        this.Guild = guild;
        this.User = user;
        this.SetBy = setBy;
        this.SetAt = ItemState.Stored(setAt);
        this.Duration = duration;
        this.MuteRole = muteRole;
    }

    public GuildId Guild { get; }
    public UserId User { get; }
    /// <summary>A moderator for <c>/Mute</c>; the system for a spam mute (spec 3.7).</summary>
    public ModerationActor SetBy { get; }
    public DateTimeOffset SetAt { get; }
    public ModerationDuration Duration { get; }
    public RoleId MuteRole { get; }

    /// <summary>The set time plus the duration (Q31), so it can't come before the set time.</summary>
    public DateTimeOffset EndTime => this.SetAt + this.Duration.Value;
}

/// <summary>A mute to record: an order with the sin the same transaction just inserted.</summary>
public sealed record NewMute
{
    private NewMute(MuteOrder order, SinId sin)
    {
        this.Order = order;
        this.SinId = sin;
    }

    public MuteOrder Order { get; }
    public SinId SinId { get; }

    /// <summary>
    ///     Fails only for a self-mute, which every command's validation refuses first (Q32). A Validation because it can
    ///     fail (TD-5).
    /// </summary>
    public static Validation<Error, NewMute> Create(MuteOrder order, SinId sin)
        => order.SetBy is ModerationActor.Moderator(var moderator) && moderator.Value == order.User.Value
            ? new Invalid("A moderator cannot mute themselves.")
            : Success<Error, NewMute>(new NewMute(order, sin));
}
