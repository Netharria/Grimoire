// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Ban;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     The ban handoff over the live tables, with every call in the shared <see cref="Journal" /> as
///     <c>handoff Name</c>. <see cref="AwaitRecorded" /> never waits: it answers with the sin the event recorded, or
///     with <see cref="RecordsWith" />'s, or None, as if the 5 seconds had passed.
/// </summary>
public sealed class FakeBanHandoff(Journal journal) : IBanHandoffIO
{
    private readonly Atom<HashMap<PendingBan, SinId>> _recorded = Atom(
        HashMap<PendingBan, SinId>()
    );
    private readonly Atom<Option<SinId>> _recordsWith = Atom(Option<SinId>.None);
    private readonly LiveBanHandoffIO _tables = new(TimeProvider.System);

    public IO<PendingBan> ExpectBan(GuildId guild, UserId user, BanClaim claim) =>
        this.Logged("ExpectBan", this._tables.ExpectBan(guild, user, claim));

    public IO<Option<PendingBan>> TakeBan(GuildId guild, UserId user) =>
        this.Logged("TakeBan", this._tables.TakeBan(guild, user));

    public IO<Unit> CancelBan(GuildId guild, UserId user) =>
        this.Logged("CancelBan", this._tables.CancelBan(guild, user));

    public IO<Unit> Recorded(PendingBan pending, SinId sin) =>
        this.Logged(
            "Recorded",
            IO.lift(() =>
            {
                this._recorded.Swap(recorded => recorded.AddOrUpdate(pending, sin));
                return unit;
            })
        );

    public IO<Option<SinId>> AwaitRecorded(PendingBan pending, TimeSpan timeout) =>
        this.Logged(
            "AwaitRecorded",
            IO.lift(() => this._recorded.Value.Find(pending) || this._recordsWith.Value)
        );

    public IO<Unit> ExpectUnban(GuildId guild, UserId user, ModeratorId moderator) =>
        this.Logged("ExpectUnban", this._tables.ExpectUnban(guild, user, moderator));

    public IO<Option<ModeratorId>> TakeUnban(GuildId guild, UserId user) =>
        this.Logged("TakeUnban", this._tables.TakeUnban(guild, user));

    public IO<Unit> CancelUnban(GuildId guild, UserId user) =>
        this.Logged("CancelUnban", this._tables.CancelUnban(guild, user));

    /// <summary>The event records the next awaited ban with this id, as if it arrived in time.</summary>
    public FakeBanHandoff RecordsWith(SinId sin)
    {
        this._recordsWith.Swap(_ => sin);
        return this;
    }

    private IO<A> Logged<A>(string name, IO<A> call) =>
        IO.lift(() => journal.Add($"handoff {name}")).Bind(_ => call);
}
