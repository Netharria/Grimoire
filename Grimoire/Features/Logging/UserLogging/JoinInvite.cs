// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Discord;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>Which invite a member joined through, as far as the bot can tell.</summary>
public closed record InviteUsed
{
    /// <summary>How many invites <see cref="Several" /> names.</summary>
    public const int SeveralShown = 3;

    /// <summary>The <c>grimoire.join.invite</c> tag.</summary>
    public abstract string Tag { get; }

    /// <summary>
    ///     Vanity only when the invites were compared and none matched, and the guild has a vanity URL. A refused
    ///     listing is <see cref="CannotSee" />; an untracked guild or a failed listing is <see cref="Unknown" />. Pure.
    /// </summary>
    [Pure]
    public static InviteUsed Of(Fin<InviteMatch> matched, bool hasVanityUrl) =>
        matched.Match<InviteUsed>(
            match => match switch
            {
                InviteMatch.Found found => new Invite(found.Invite.Url, found.Uses, found.Invite.Inviter),
                InviteMatch.Several several => new Several(
                    several.Invites.Take(SeveralShown).Map(invite => invite.Url), several.Invites.Count),
                InviteMatch.NoneFound when hasVanityUrl => new Vanity(),
                InviteMatch.Untracked or InviteMatch.NoneFound => new Unknown()
            },
            error => error is Forbidden ? new CannotSee() : new Unknown());

    /// <param name="Uses">The invite's uses, this join included.</param>
    public sealed record Invite(InviteUrl Url, int Uses, Option<Username> Creator) : InviteUsed
    {
        public override string Tag => "invite";
    }

    /// <summary>More than one invite could explain the join.</summary>
    /// <param name="Urls">The first <see cref="SeveralShown" /> of them, in code order.</param>
    /// <param name="Count">How many there were.</param>
    public sealed record Several(Seq<InviteUrl> Urls, int Count) : InviteUsed
    {
        public override string Tag => "several";
    }

    public sealed record Vanity : InviteUsed
    {
        public override string Tag => "vanity";
    }

    /// <summary>The bot lacks Manage Server, so it can't list invites.</summary>
    public sealed record CannotSee : InviteUsed
    {
        public override string Tag => "cannot_see";
    }

    /// <summary>The guild wasn't tracked yet, no invite explains the join, or the listing failed.</summary>
    public sealed record Unknown : InviteUsed
    {
        public override string Tag => "unknown";
    }
}

/// <summary>Which invite a join used: the guild's invites listed now, compared with the tracked ones.</summary>
public static class Invites<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IInviteTrackerIO>
{
    private const string Category = "Grimoire.UserLog";

    /// <summary>
    ///     Never fails: a refused listing forgets the guild's invites and is CannotSee; any other failure is logged
    ///     and Unknown, with the state untouched.
    /// </summary>
    public static Eff<RT, InviteUsed> Used(GuildId guild) =>
        from at in Clock<RT>.UtcNow
        from read in Boundary<RT>.Attempt(Discord<RT>.GetInvites(guild))
        from used in Compared(guild, read, at)
        select used;

    private static Eff<RT, InviteUsed> Compared(GuildId guild, Fin<InviteListing> read, DateTimeOffset at) =>
        read.Match(
            listing => InviteTracker<RT>.Listed(guild, listing, at)
                .Map(match => InviteUsed.Of(match, listing.HasVanityUrl)),
            error => error is Forbidden
                ? InviteTracker<RT>.Forget(guild).Map(_ => InviteUsed.Of(error, false))
                : Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                        "Could not tell which invite a join used in guild {GuildId}: {Reason}", guild.Value,
                        error.Message)
                    .Map(_ => InviteUsed.Of(error, false)));
}
