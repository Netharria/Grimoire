// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Discord;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>The live cache, which is in memory, with each call journaled.</summary>
public sealed class FakeKnownProfiles(Journal journal) : IKnownProfilesIO
{
    private readonly LiveKnownProfilesIO _profiles = new();

    public int Count => this._profiles.Count;

    public IO<Option<StoredProfile>> Find(GuildId guild, UserId user) =>
        IO.lift(() => journal.Add("profiles Find")).Bind(_ => this._profiles.Find(guild, user));

    public IO<bool> Claim(
        GuildId guild,
        UserId user,
        Option<StoredProfile> expected,
        StoredProfile recorded
    ) =>
        IO.lift(() => journal.Add("profiles Claim"))
            .Bind(_ => this._profiles.Claim(guild, user, expected, recorded));

    public IO<Unit> Fill(GuildId guild, Seq<(UserId User, StoredProfile Profile)> recorded) =>
        IO.lift(() => journal.Add("profiles Fill")).Bind(_ => this._profiles.Fill(guild, recorded));

    public IO<Unit> Forget(GuildId guild, UserId user) =>
        IO.lift(() => journal.Add("profiles Forget")).Bind(_ => this._profiles.Forget(guild, user));

    public IO<Unit> ForgetGuild(GuildId guild) =>
        IO.lift(() => journal.Add("profiles ForgetGuild"))
            .Bind(_ => this._profiles.ForgetGuild(guild));

    /// <summary>The entry as it is now, without a journal line.</summary>
    public Option<StoredProfile> Peek(GuildId guild, UserId user) =>
        this._profiles.Find(guild, user).Run();
}

/// <summary>Answers every join with <see cref="Answer" />, journaled.</summary>
public sealed class FakeInvites(Journal journal) : IInviteTrackerIO
{
    private readonly LiveInviteTrackerIO _tracker = new();

    public IO<Unit> Track(GuildId guild, InviteListing listing, DateTimeOffset at) =>
        IO.lift(() => journal.Add("invites Track"))
            .Bind(_ => this._tracker.Track(guild, listing, at));

    public IO<InviteMatch> Listed(GuildId guild, InviteListing listing, DateTimeOffset at) =>
        IO.lift(() => journal.Add("invites Listed"))
            .Bind(_ => this._tracker.Listed(guild, listing, at));

    public IO<Unit> Created(GuildId guild, InviteSnapshot invite) =>
        IO.lift(() => journal.Add("invites Created"))
            .Bind(_ => this._tracker.Created(guild, invite));

    public IO<bool> Deleted(GuildId guild, InviteCode code, DateTimeOffset at) =>
        IO.lift(() => journal.Add("invites Deleted"))
            .Bind(_ => this._tracker.Deleted(guild, code, at));

    public IO<Unit> Forget(GuildId guild) =>
        IO.lift(() => journal.Add("invites Forget")).Bind(_ => this._tracker.Forget(guild));

    /// <summary>The guild's state as it is now, without a journal line; None when untracked.</summary>
    public Option<GuildInvites> Of(GuildId guild) => this._tracker.Of(guild);
}
