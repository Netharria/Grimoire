// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.UserLogging;

public static class InviteTracker<RT>
    where RT : Has<Eff<RT>, IInviteTrackerIO>
{
    public static Eff<RT, Unit> Track(GuildId guild, InviteListing listing, DateTimeOffset at) =>
        Trait.Bind(tracker => tracker.Track(guild, listing, at).As());

    private static Eff<RT, IInviteTrackerIO> Trait => Has<Eff<RT>, RT, IInviteTrackerIO>.ask.As();

    public static Eff<RT, InviteMatch> Listed(
        GuildId guild,
        InviteListing listing,
        DateTimeOffset at
    ) => Trait.Bind(tracker => tracker.Listed(guild, listing, at).As());

    public static Eff<RT, Unit> Created(GuildId guild, InviteSnapshot invite) =>
        Trait.Bind(tracker => tracker.Created(guild, invite).As());

    public static Eff<RT, bool> Deleted(GuildId guild, InviteCode code, DateTimeOffset at) =>
        Trait.Bind(tracker => tracker.Deleted(guild, code, at).As());

    public static Eff<RT, Unit> Forget(GuildId guild) =>
        Trait.Bind(tracker => tracker.Forget(guild).As());
}

/// <summary>Every tracked guild's invites, in memory. Each call applies one pure transition atomically.</summary>
public interface IInviteTrackerIO
{
    IO<Unit> Track(GuildId guild, InviteListing listing, DateTimeOffset at);

    IO<InviteMatch> Listed(GuildId guild, InviteListing listing, DateTimeOffset at);

    IO<Unit> Created(GuildId guild, InviteSnapshot invite);

    /// <summary>True when a tracked invite was marked gone.</summary>
    IO<bool> Deleted(GuildId guild, InviteCode code, DateTimeOffset at);

    IO<Unit> Forget(GuildId guild);
}

/// <summary>
///     One <see cref="AtomHashMap{K,V}" /> of each tracked guild's invites, changed by <see cref="InviteTracking" />
///     in <c>SwapKey</c>. <c>SwapKey</c> may run the function more than once; the result of the run that's kept is
///     returned.
/// </summary>
public sealed class LiveInviteTrackerIO : IInviteTrackerIO
{
    private readonly AtomHashMap<GuildId, GuildInvites> _guilds = AtomHashMap<
        GuildId,
        GuildInvites
    >();

    public IO<Unit> Track(GuildId guild, InviteListing listing, DateTimeOffset at) =>
        IO.lift(() =>
        {
            this._guilds.SwapKey(guild, before => Some(InviteTracking.Track(before, listing, at)));
            return unit;
        });

    public IO<InviteMatch> Listed(GuildId guild, InviteListing listing, DateTimeOffset at) =>
        IO.lift(() =>
        {
            InviteMatch match = new InviteMatch.Untracked();
            this._guilds.SwapKey(guild, before =>
            {
                var (found, after) = InviteTracking.Listed(before, listing, at);
                match = found;
                return Some(after);
            });
            return match;
        });

    public IO<Unit> Created(GuildId guild, InviteSnapshot invite) =>
        IO.lift(() =>
        {
            this._guilds.SwapKey(guild, before => InviteTracking.Created(before, invite));
            return unit;
        });

    public IO<bool> Deleted(GuildId guild, InviteCode code, DateTimeOffset at) =>
        IO.lift(() =>
        {
            var marked = false;
            this._guilds.SwapKey(guild, before =>
            {
                var (changed, after) = InviteTracking.Deleted(before, code, at);
                marked = changed;
                return after;
            });
            return marked;
        });

    public IO<Unit> Forget(GuildId guild) =>
        IO.lift(() =>
        {
            this._guilds.Remove(guild);
            return unit;
        });

    /// <summary>The guild's state as it is now; None when it's untracked.</summary>
    public Option<GuildInvites> Of(GuildId guild) => this._guilds.Find(guild);
}

/// <summary>Every change to a guild's tracked invites. Pure.</summary>
public static class InviteTracking
{
    /// <summary>How long a deleted invite, or a leftover join, can still explain a join.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     The listing as the guild's state, keeping the deleted invites and the leftover joins still inside the window.
    /// </summary>
    [Pure]
    public static GuildInvites Track(
        Option<GuildInvites> before,
        InviteListing listing,
        DateTimeOffset at
    )
    {
        var pruned = before.Map(invites => Pruned(invites, at));
        return After(pruned, listing, None, pruned.Bind(invites => invites.Leftover));
    }

    /// <summary>
    ///     Which invite the listing shows was used, compared with the state before, and the state after. An invite is a
    ///     candidate when its uses went up, when it's new with a use, or when it vanished with one use left (counted at
    ///     one more use). Exactly one candidate is the match. Uses beyond this join are kept as leftover joins, which a
    ///     later listing with no candidate reports in turn.
    /// </summary>
    [Pure]
    public static (InviteMatch Match, GuildInvites After) Listed(
        Option<GuildInvites> before,
        InviteListing listing,
        DateTimeOffset at
    ) =>
        before
            .Map(invites => Pruned(invites, at))
            .Match(
                stored =>
                {
                    var candidates = Candidates(stored, listing);
                    var (match, leftover) = candidates.IsEmpty
                        ? FromLeftover(stored.Leftover)
                        : (
                            MatchOf(candidates.Map(candidate => candidate.Found)),
                            WithLeftover(stored.Leftover, candidates, at)
                        );
                    return (match, After(Some(stored), listing, FoundCode(match), leftover));
                },
                () => (new InviteMatch.Untracked().As(), After(None, listing, None, None))
            );

    /// <summary>
    ///     Without the deleted invites and the leftover joins past the window, and the live invites whose expiry has
    ///     passed.
    /// </summary>
    [Pure]
    public static GuildInvites Pruned(GuildInvites invites, DateTimeOffset at) =>
        new(
            invites.Invites.Filter(tracked =>
                tracked switch
                {
                    TrackedInvite.Gone gone => at - gone.At < Window,
                    TrackedInvite.Live => !tracked.Invite.Expiry.HasPassed(at),
                }
            ),
            invites.Leftover.Filter(leftover => at - leftover.At < Window)
        );

    /// <summary>The next leftover join, if any, and what's left after it.</summary>
    private static (InviteMatch Match, Option<LeftoverJoins> Leftover) FromLeftover(
        Option<LeftoverJoins> leftover
    ) =>
        leftover.Match(
            joins =>
                (
                    MatchOf(joins.Candidates),
                    joins.Remaining > 1
                        ? Some(joins with { Remaining = joins.Remaining - 1 })
                        : None
                ),
            () => (new InviteMatch.NoneFound(), Option<LeftoverJoins>.None)
        );

    private static Option<InviteCode> FoundCode(InviteMatch match) =>
        match is InviteMatch.Found found ? Some(found.Invite.Code) : None;

    /// <summary>Each candidate with the joins it shows: its uses gained, or one for a vanished invite.</summary>
    private static Seq<(InviteMatch.Found Found, int Joins)> Candidates(
        GuildInvites stored,
        InviteListing listing
    )
    {
        var listed = toHashMap(listing.Invites.Map(invite => (invite.Code, invite)));
        Seq<(InviteMatch.Found Found, int Joins)> moved = listing.Invites.Choose(invite =>
            (
                invite.Uses
                - stored.Invites.Find(invite.Code).Map(tracked => tracked.Invite.Uses).IfNone(0)
            ) switch
            {
                > 0 and var joins => Some((new InviteMatch.Found(invite, invite.Uses), joins)),
                _ => None,
            }
        );
        Seq<(InviteMatch.Found Found, int Joins)> vanished = stored
            .Invites.Values.ToSeq()
            .Filter(tracked =>
                !listed.ContainsKey(tracked.Invite.Code)
                && tracked.Invite.Limit.HasOneLeft(tracked.Invite.Uses)
            )
            .Map(tracked => (new InviteMatch.Found(tracked.Invite, tracked.Invite.Uses + 1), 1));
        return toSeq(
            (moved + vanished).OrderBy(
                candidate => candidate.Found.Invite.Code.Value,
                StringComparer.Ordinal
            )
        );
    }

    private static InviteMatch MatchOf(Seq<InviteMatch.Found> candidates) =>
        candidates.Count switch
        {
            0 => new InviteMatch.NoneFound(),
            1 => candidates[0],
            _ => new InviteMatch.Several(candidates.Map(found => found.Invite)),
        };

    /// <summary>Adds the invite to a tracked guild; an untracked guild stays untracked.</summary>
    [Pure]
    public static Option<GuildInvites> Created(
        Option<GuildInvites> before,
        InviteSnapshot invite
    ) =>
        before.Map(stored =>
            stored with
            {
                Invites = stored.Invites.AddOrUpdate(invite.Code, new TrackedInvite.Live(invite)),
            }
        );

    /// <summary>
    ///     The leftover joins with those this listing showed beyond its own join added: the candidates joined by code,
    ///     the counts summed.
    /// </summary>
    private static Option<LeftoverJoins> WithLeftover(
        Option<LeftoverJoins> leftover,
        Seq<(InviteMatch.Found Found, int Joins)> candidates,
        DateTimeOffset at
    )
    {
        var extra = candidates.Sum(candidate => candidate.Joins) - 1;
        if (extra <= 0)
            return leftover;
        var found = candidates.Map(candidate => candidate.Found);
        return leftover.Match(
            joins => new LeftoverJoins(
                toSeq(
                    joins
                        .Candidates.Filter(old =>
                            !found.Exists(candidate => candidate.Invite.Code == old.Invite.Code)
                        )
                        .Concat(found)
                        .OrderBy(candidate => candidate.Invite.Code.Value, StringComparer.Ordinal)
                ),
                joins.Remaining + extra,
                at
            ),
            () => new LeftoverJoins(found, extra, at)
        );
    }

    /// <summary>Marks a tracked invite gone at <paramref name="at" />. Marked is false when nothing changed.</summary>
    [Pure]
    public static (bool Marked, Option<GuildInvites> After) Deleted(
        Option<GuildInvites> before,
        InviteCode code,
        DateTimeOffset at
    ) =>
        before
            .Bind(stored =>
                stored
                    .Invites.Find(code)
                    .Bind(tracked =>
                        tracked is TrackedInvite.Live live
                            ? Some(
                                stored with
                                {
                                    Invites = stored.Invites.SetItem(
                                        code,
                                        new TrackedInvite.Gone(live.Invite, at)
                                    ),
                                }
                            )
                            : None
                    )
            )
            .Match(after => (true, Some(after)), () => (false, before));

    /// <summary>
    ///     The listing as live invites, each at the larger of its listed and stored uses, plus the stored deleted
    ///     invites the listing doesn't hold, except the one that was matched, and the leftover joins given.
    /// </summary>
    private static GuildInvites After(
        Option<GuildInvites> stored,
        InviteListing listing,
        Option<InviteCode> matched,
        Option<LeftoverJoins> leftover
    )
    {
        var previous = stored
            .Map(invites => invites.Invites)
            .IfNone(HashMap<InviteCode, TrackedInvite>());
        var live = listing.Invites.Map(invite =>
            (
                invite.Code,
                new TrackedInvite.Live(
                    invite with
                    {
                        Uses = Math.Max(
                            invite.Uses,
                            previous.Find(invite.Code).Map(tracked => tracked.Invite.Uses).IfNone(0)
                        ),
                    }
                ).As()
            )
        );
        var listed = toHashMap(live);
        var gone = previous.Filter(
            (code, tracked) =>
                tracked is TrackedInvite.Gone && !listed.ContainsKey(code) && matched != Some(code)
        );
        return new GuildInvites(gone + listed, leftover);
    }
}

/// <summary>What a fresh listing says about the join that prompted it.</summary>
public closed record InviteMatch
{
    /// <param name="Uses">The invite's uses, this join included.</param>
    public sealed record Found(InviteSnapshot Invite, int Uses) : InviteMatch;

    public sealed record NoneFound : InviteMatch;

    /// <summary>More than one invite could explain the join, in code order.</summary>
    public sealed record Several(Seq<InviteSnapshot> Invites) : InviteMatch;

    /// <summary>The guild had no state to compare with; the listing starts it.</summary>
    public sealed record Untracked : InviteMatch;

    /// <summary>This case as a <see cref="InviteMatch" />.</summary>
    public InviteMatch As() => this;
}

/// <summary>One invite as the bot last knew it.</summary>
public closed record TrackedInvite
{
    public abstract InviteSnapshot Invite { get; }

    public sealed record Live(InviteSnapshot Invite) : TrackedInvite
    {
        public override InviteSnapshot Invite { get; } = Invite;
    }

    /// <summary>Discord said at <paramref name="At" /> that it was deleted: revoked, expired or used up.</summary>
    public sealed record Gone(InviteSnapshot Invite, DateTimeOffset At) : TrackedInvite
    {
        public override InviteSnapshot Invite { get; } = Invite;
    }

    /// <summary>This case as a <see cref="TrackedInvite" />.</summary>
    public TrackedInvite As() => this;
}

/// <summary>Joins a listing showed beyond the one join that read it.</summary>
/// <param name="Candidates">The invites they could have used, in code order.</param>
/// <param name="Remaining">How many joins are left to report.</param>
/// <param name="At">When the listing showed them.</param>
public sealed record LeftoverJoins(
    Seq<InviteMatch.Found> Candidates,
    int Remaining,
    DateTimeOffset At
);

/// <summary>A tracked guild's invites by code. A guild with no entry in the tracker is untracked.</summary>
/// <param name="Leftover">Joins a listing showed that no join has reported yet.</param>
public sealed record GuildInvites(
    HashMap<InviteCode, TrackedInvite> Invites,
    Option<LeftoverJoins> Leftover = default
);
