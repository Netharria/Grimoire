// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.UserLogging;

public static class KnownProfiles<RT>
    where RT : Has<Eff<RT>, IKnownProfilesIO>
{
    public static Eff<RT, Option<StoredProfile>> Find(GuildId guild, UserId user) =>
        Trait.Bind(profiles => profiles.Find(guild, user).As());

    private static Eff<RT, IKnownProfilesIO> Trait => Has<Eff<RT>, RT, IKnownProfilesIO>.ask.As();

    public static Eff<RT, bool> Claim(
        GuildId guild,
        UserId user,
        Option<StoredProfile> expected,
        StoredProfile recorded
    ) => Trait.Bind(profiles => profiles.Claim(guild, user, expected, recorded).As());

    public static Eff<RT, Unit> Fill(
        GuildId guild,
        Seq<(UserId User, StoredProfile Profile)> recorded
    ) => Trait.Bind(profiles => profiles.Fill(guild, recorded).As());

    public static Eff<RT, Unit> Forget(GuildId guild, UserId user) =>
        Trait.Bind(profiles => profiles.Forget(guild, user).As());

    public static Eff<RT, Unit> ForgetGuild(GuildId guild) =>
        Trait.Bind(profiles => profiles.ForgetGuild(guild).As());
}

/// <summary>
///     Each member's values as last recorded, in memory: what a member update is compared against. An entry is set only
///     after its values are stored.
/// </summary>
public interface IKnownProfilesIO
{
    IO<Option<StoredProfile>> Find(GuildId guild, UserId user);

    /// <summary>
    ///     Replaces the entry only if it still equals <paramref name="expected" /> (None: no entry). True when it did.
    /// </summary>
    IO<bool> Claim(
        GuildId guild,
        UserId user,
        Option<StoredProfile> expected,
        StoredProfile recorded
    );

    /// <summary>
    ///     Adds an entry for each member that has none; an entry already there is kept.
    /// </summary>
    IO<Unit> Fill(GuildId guild, Seq<(UserId User, StoredProfile Profile)> recorded);

    IO<Unit> Forget(GuildId guild, UserId user);

    /// <summary>Removes every entry of one guild.</summary>
    IO<Unit> ForgetGuild(GuildId guild);
}

/// <summary>One <see cref="AtomHashMap{K,V}" /> of every member the bot has seen; emptied only by leaves and restarts.</summary>
public sealed class LiveKnownProfilesIO : IKnownProfilesIO
{
    private readonly AtomHashMap<(GuildId, UserId), StoredProfile> _profiles = AtomHashMap<
        (GuildId, UserId),
        StoredProfile
    >();

    /// <summary>How many members it holds.</summary>
    public int Count => this._profiles.Count;

    public IO<Option<StoredProfile>> Find(GuildId guild, UserId user) =>
        IO.lift(() => this._profiles.Find((guild, user)));

    public IO<bool> Claim(
        GuildId guild,
        UserId user,
        Option<StoredProfile> expected,
        StoredProfile recorded
    ) =>
        IO.lift(() =>
        {
            var claimed = false;
            this._profiles.SwapKey((guild, user), current =>
            {
                claimed = current == expected;
                return claimed ? Some(recorded) : current;
            });
            return claimed;
        });

    public IO<Unit> Fill(GuildId guild, Seq<(UserId User, StoredProfile Profile)> recorded) =>
        IO.lift(() =>
        {
            foreach (var (user, profile) in recorded)
                this._profiles.TryAdd((guild, user), profile);
            return unit;
        });

    public IO<Unit> Forget(GuildId guild, UserId user) =>
        IO.lift(() =>
        {
            this._profiles.Remove((guild, user));
            return unit;
        });

    public IO<Unit> ForgetGuild(GuildId guild) =>
        IO.lift(() =>
        {
            this._profiles.FilterInPlace((key, _) => key.Item1 != guild);
            return unit;
        });
}
