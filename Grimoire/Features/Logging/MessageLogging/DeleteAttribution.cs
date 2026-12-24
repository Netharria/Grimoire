// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.MessageLogging;

/// <summary>
///     Who deleted a message, from the audit log. Never fails, except at shutdown: a refused read is the guild issue,
///     any other failure a log line and a counter, and either way the delete is logged without a deleter.
/// </summary>
public static class DeleteAttribution<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, IDeleteClaimIO>
{
    /// <summary>The newest entry for the author in the channel with a unit left, one unit taken.</summary>
    public static Eff<RT, Deleter> Claim(GuildId guild, ChannelId channel, UserId author) =>
        Attributed(
            guild,
            DeleteAuditKind.Message,
            (entries, now) =>
                (DeleteClaims.ForAuthor(entries, channel, author, now), ClaimRule.Newest),
            entry => entry.Responsible.Map(id => new Deleter.Moderator(id, None).As())
        );

    private static Eff<RT, Deleter> Attributed(
        GuildId guild,
        DeleteAuditKind kind,
        Func<Seq<DeleteAuditEntry>, DateTimeOffset, (Seq<DeleteAuditEntry>, ClaimRule)> candidates,
        Func<DeleteAuditEntry, Option<Deleter>> deleter
    ) =>
        from read in Boundary<RT>.Attempt(Discord<RT>.RecentDeletes(guild, kind))
        from result in read.Match(
            entries => Claimed(entries, candidates, deleter),
            error => Failed(guild, error)
        )
        select result;

    private static Eff<RT, Deleter> Claimed(
        Seq<DeleteAuditEntry> entries,
        Func<Seq<DeleteAuditEntry>, DateTimeOffset, (Seq<DeleteAuditEntry>, ClaimRule)> candidates,
        Func<DeleteAuditEntry, Option<Deleter>> deleter
    ) =>
        from now in Clock<RT>.UtcNow
        let picked = candidates(entries, now)
        from claimed in Claims.Bind(claims => claims.Claim(picked.Item1, picked.Item2, now).As())
        let found = claimed.Bind(deleter)
        from _ in Tagged(found.IsSome ? "claimed" : "none")
        select found.IfNone(() => new Deleter.Unknown());

    private static Eff<RT, IDeleteClaimIO> Claims => Has<Eff<RT>, RT, IDeleteClaimIO>.ask.As();

    private static Eff<RT, Unit> Tagged(string attribution) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.MessageAttribution, attribution)));

    /// <summary>Shutdown gets through; anything else is logged, counted and answered as Unknown.</summary>
    private static Eff<RT, Deleter> Failed(GuildId guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
            shuttingDown
                ? Eff<RT, Deleter>.Fail(error)
                : Reported(guild, error).Map(_ => new Deleter.Unknown().As())
        );

    private static Eff<RT, Unit> Reported(GuildId guild, Error error) =>
        error is Forbidden
            ? from _ in Tagged("forbidden")
            from __ in Log<RT>.Information(
                Category,
                "Could not read the audit log in guild {GuildId}: {Reason}",
                guild.Value,
                error.Message
            )
            from ___ in Boundary<RT>.Quietly(
                GuildIssues<RT>.Report(GuildIssueCatalog.CannotReadAuditLog(guild)),
                Category,
                "Could not report the audit log issue to guild {GuildId}",
                guild.Value
            )
            select unit
            : from _ in Tagged("failed")
            from __ in Telemetry<RT>.Count(
                Counter.AttributionFailures,
                Tags.Of((TelemetryNames.Outcome, Outcome.Classify(error, false).ToString()))
            )
            from ___ in Log<RT>.Information(
                Category,
                "Could not read the audit log in guild {GuildId}, so the delete is logged without a deleter: {Reason}",
                guild.Value,
                error.Message
            )
            select unit;

    private const string Category = "Grimoire.MessageLog";

    /// <summary>
    ///     A delete of a message the log never saved still uses up its unit. By the author when the cache knew them;
    ///     otherwise only when one entry in the channel has a unit left.
    /// </summary>
    public static Eff<RT, Unit> AbsorbUnsaved(
        GuildId guild,
        ChannelId channel,
        Option<UserId> author
    ) =>
        Attributed(
                guild,
                DeleteAuditKind.Message,
                (entries, now) =>
                    author.Match(
                        id => (DeleteClaims.ForAuthor(entries, channel, id, now), ClaimRule.Newest),
                        () => (DeleteClaims.InChannel(entries, channel, now), ClaimRule.OnlyOneLeft)
                    ),
                _ => Option<Deleter>.None
            )
            .Map(_ => unit);

    /// <summary>The bulk entry for this channel and count from the last minute, claimed whole, with its reason.</summary>
    public static Eff<RT, Deleter> ClaimBulk(GuildId guild, ChannelId channel, int count) =>
        Attributed(
            guild,
            DeleteAuditKind.Bulk,
            (entries, now) => (DeleteClaims.ForBulk(entries, channel, count, now), ClaimRule.Whole),
            entry => entry.Responsible.Map(id => new Deleter.Moderator(id, entry.Reason).As())
        );
}

/// <summary>Who deleted a message, as the delete log names them.</summary>
public closed record Deleter
{
    /// <summary>The <c>grimoire.message.deleter</c> tag.</summary>
    public abstract string Tag { get; }

    /// <summary>The bot, which said why before it deleted.</summary>
    public sealed record Bot(BotDeletion Reason) : Deleter
    {
        public override string Tag => "bot";
    }

    /// <summary>Whoever an audit entry names. <paramref name="Reason" /> is the entry's, shown for a bulk delete.</summary>
    public sealed record Moderator(UserId Id, Option<string> Reason) : Deleter
    {
        public override string Tag => "moderator";
    }

    /// <summary>The author themselves, or nobody the audit log names.</summary>
    public sealed record Unknown : Deleter
    {
        public override string Tag => "unknown";
    }

    /// <summary>This case as a <see cref="Deleter" />.</summary>
    public Deleter As() => this;
}
