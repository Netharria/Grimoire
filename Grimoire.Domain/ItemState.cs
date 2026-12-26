// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     Where a mute, channel lock or thread lock is in its life. Each state holds exactly the who/when it
///     needs, as the tables' check constraints require. Transitions only move forward: Pending → Active, and Pending or
///     Active → Expired or Removed.
/// </summary>
public closed record ItemState
{
    public Fin<ItemState> Activate(DateTimeOffset at) =>
        this is Pending ? new Active(at) : this.Refused("activated");

    private Fin<ItemState> Refused(string transition) =>
        new Invalid($"An item that is {this.GetType().Name} can't be {transition}.");

    public Fin<ItemState> Expire(DateTimeOffset at) =>
        this.InForce ? new Expired(at) : this.Refused("expired");

    /// <summary>In force: recorded, and either applied (Active) or waiting to be (Pending).</summary>
    public bool InForce => this is Pending or Active;

    public Fin<ItemState> Remove(
        ModeratorId by,
        Option<ModerationReason> reason,
        DateTimeOffset at
    ) => this.InForce ? new Removed(at, by, reason) : this.Refused("removed");

    /// <summary>Recorded and not applied yet.</summary>
    public sealed record Pending : ItemState;

    public sealed record Active(DateTimeOffset At) : ItemState;

    /// <summary>It ran out. A Pending item can expire before it is applied.</summary>
    public sealed record Expired(DateTimeOffset At) : ItemState;

    /// <summary>A moderator ended it, or a newer mute or lock of the same member or channel replaced it.</summary>
    public sealed record Removed(DateTimeOffset At, ModeratorId By, Option<ModerationReason> Reason)
        : ItemState;

    /// <summary>This case as a <see cref="ItemState" />.</summary>
    public ItemState As() => this;
}
