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

/// <summary>Who deleted a message, as the delete log names them.</summary>
public abstract record Deleter
{
    private Deleter()
    {
    }

    /// <summary>The <c>grimoire.message.deleter</c> tag.</summary>
    public abstract string Tag { get; }

    /// <summary>The bot, which said why before it deleted.</summary>
    public sealed record Bot(BotDeletionReason Reason) : Deleter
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
}

/// <summary>Which candidate a claim may take a unit from.</summary>
public enum ClaimRule
{
    /// <summary>The newest candidate with a unit left: one unit.</summary>
    Newest,

    /// <summary>One unit, only when exactly one candidate has a unit left.</summary>
    OnlyOneLeft,

    /// <summary>The newest candidate nothing was claimed from, all of it: a bulk delete is one act.</summary>
    Whole
}

/// <summary>The units claimed from each audit entry, and when the entry was last claimed from.</summary>
public sealed record DeleteClaimState(HashMap<AuditEntryId, (int Claimed, DateTimeOffset At)> Entries)
{
    public static DeleteClaimState Empty { get; } = new(HashMap<AuditEntryId, (int, DateTimeOffset)>());

    public int ClaimedFrom(AuditEntryId entry) => this.Entries.Find(entry).Map(found => found.Claimed).IfNone(0);
}

/// <summary>How deletes claim units of audit entries. Pure.</summary>
public static class DeleteClaims
{
    /// <summary>How old a message delete entry may be and still name a delete; claims are kept as long.</summary>
    public static readonly TimeSpan MessageWindow = TimeSpan.FromMinutes(10);

    /// <summary>How old a bulk delete entry may be.</summary>
    public static readonly TimeSpan BulkWindow = TimeSpan.FromMinutes(1);

    /// <summary>The message entries in the window for this author in this channel.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> ForAuthor(Seq<DeleteAuditEntry> entries, ChannelId channel, UserId author,
        DateTimeOffset now) =>
        InChannel(entries, channel, now).Filter(entry => entry.Author == Some(author));

    /// <summary>The message entries in the window in this channel, whoever they're about.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> InChannel(Seq<DeleteAuditEntry> entries, ChannelId channel,
        DateTimeOffset now) =>
        entries.Filter(entry => entry.Kind is DeleteAuditKind.Message && entry.Channel == channel
                                                                     && now - entry.At <= MessageWindow);

    /// <summary>The bulk entries in the window for this channel with this many messages.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> ForBulk(Seq<DeleteAuditEntry> entries, ChannelId channel, int count,
        DateTimeOffset now) =>
        entries.Filter(entry => entry.Kind is DeleteAuditKind.Bulk && entry.Channel == channel
                                                                  && entry.Count == count
                                                                  && now - entry.At <= BulkWindow);

    /// <summary>
    ///     Takes a unit (or, with <see cref="ClaimRule.Whole" />, every unit) from the candidate the rule picks.
    ///     Entries last claimed from more than <see cref="MessageWindow" /> ago are dropped first.
    /// </summary>
    [Pure]
    public static (DeleteClaimState State, Option<DeleteAuditEntry> Claimed) Claim(DeleteClaimState state,
        Seq<DeleteAuditEntry> candidates, ClaimRule rule, DateTimeOffset now)
    {
        var kept = new DeleteClaimState(state.Entries.Filter(entry => now - entry.At <= MessageWindow));
        var newestFirst = toSeq(candidates.OrderByDescending(entry => entry.At).ThenByDescending(entry => entry.Id.Value));
        var left = newestFirst.Filter(entry => entry.Count > kept.ClaimedFrom(entry.Id));
        var chosen = rule switch
        {
            ClaimRule.Newest => left.Head,
            ClaimRule.OnlyOneLeft => left.Count == 1 ? left.Head : None,
            _ => newestFirst.Find(entry => kept.ClaimedFrom(entry.Id) == 0)
        };

        return chosen.Match(
            Some: entry => (new DeleteClaimState(kept.Entries.AddOrUpdate(entry.Id,
                (rule is ClaimRule.Whole ? entry.Count : kept.ClaimedFrom(entry.Id) + 1, now))), Some(entry)),
            None: () => (kept, Option<DeleteAuditEntry>.None));
    }
}

/// <summary>The claims, in memory. A claim is atomic, so two deletes never take the same unit.</summary>
public interface IDeleteClaimIO
{
    IO<Option<DeleteAuditEntry>> Claim(Seq<DeleteAuditEntry> candidates, ClaimRule rule, DateTimeOffset now);
}

public sealed class LiveDeleteClaimIO : IDeleteClaimIO
{
    private readonly Atom<DeleteClaimState> _state = Atom(DeleteClaimState.Empty);

    public IO<Option<DeleteAuditEntry>> Claim(Seq<DeleteAuditEntry> candidates, ClaimRule rule, DateTimeOffset now) =>
        IO.lift(() =>
        {
            var claimed = Option<DeleteAuditEntry>.None;
            this._state.Swap(state =>
            {
                var (next, entry) = DeleteClaims.Claim(state, candidates, rule, now);
                claimed = entry;
                return next;
            });
            return claimed;
        });
}

/// <summary>
///     Who deleted a message, from the audit log. Never fails, except at shutdown: a refused read is the guild issue,
///     any other failure a log line and a counter, and either way the delete is logged without a deleter.
/// </summary>
public static class DeleteAttribution<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITimeIO>,
    Has<Eff<RT>, IGuildIssueIO>, Has<Eff<RT>, IDeleteClaimIO>
{
    private const string Category = "Grimoire.MessageLog";

    private static Eff<RT, IDeleteClaimIO> Claims => Has<Eff<RT>, RT, IDeleteClaimIO>.ask.As();

    /// <summary>The newest entry for the author in the channel with a unit left, one unit taken.</summary>
    public static Eff<RT, Deleter> Claim(GuildId guild, ChannelId channel, UserId author) =>
        Attributed(guild, DeleteAuditKind.Message,
            (entries, now) => (DeleteClaims.ForAuthor(entries, channel, author, now), ClaimRule.Newest),
            entry => entry.Responsible.Map(id => (Deleter)new Deleter.Moderator(id, None)));

    /// <summary>
    ///     A delete of a message the log never saved still uses up its unit, so a later delete isn't credited to the
    ///     moderator. By the author when the cache knew them; otherwise only when one entry in the channel has a unit
    ///     left.
    /// </summary>
    public static Eff<RT, Unit> AbsorbUnsaved(GuildId guild, ChannelId channel, Option<UserId> author) =>
        Attributed(guild, DeleteAuditKind.Message,
                (entries, now) => author.Match(
                    Some: id => (DeleteClaims.ForAuthor(entries, channel, id, now), ClaimRule.Newest),
                    None: () => (DeleteClaims.InChannel(entries, channel, now), ClaimRule.OnlyOneLeft)),
                _ => Option<Deleter>.None)
            .Map(_ => unit);

    /// <summary>The bulk entry for this channel and count from the last minute, claimed whole, with its reason.</summary>
    public static Eff<RT, Deleter> ClaimBulk(GuildId guild, ChannelId channel, int count) =>
        Attributed(guild, DeleteAuditKind.Bulk,
            (entries, now) => (DeleteClaims.ForBulk(entries, channel, count, now), ClaimRule.Whole),
            entry => entry.Responsible.Map(id => (Deleter)new Deleter.Moderator(id, entry.Reason)));

    private static Eff<RT, Deleter> Attributed(GuildId guild, DeleteAuditKind kind,
        Func<Seq<DeleteAuditEntry>, DateTimeOffset, (Seq<DeleteAuditEntry>, ClaimRule)> candidates,
        Func<DeleteAuditEntry, Option<Deleter>> deleter) =>
        from read in Boundary<RT>.Attempt(Discord<RT>.RecentDeletes(guild, kind))
        from result in read.Match(
            Succ: entries => Claimed(entries, candidates, deleter),
            Fail: error => Failed(guild, error))
        select result;

    private static Eff<RT, Deleter> Claimed(Seq<DeleteAuditEntry> entries,
        Func<Seq<DeleteAuditEntry>, DateTimeOffset, (Seq<DeleteAuditEntry>, ClaimRule)> candidates,
        Func<DeleteAuditEntry, Option<Deleter>> deleter) =>
        from now in Clock<RT>.UtcNow
        let picked = candidates(entries, now)
        from claimed in Claims.Bind(claims => claims.Claim(picked.Item1, picked.Item2, now).As())
        let found = claimed.Bind(deleter)
        from _ in Tagged(found.IsSome ? "claimed" : "none")
        select found.IfNone(() => new Deleter.Unknown());

    /// <summary>Shutdown gets through; anything else is logged, counted and answered as Unknown.</summary>
    private static Eff<RT, Deleter> Failed(GuildId guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown => shuttingDown
            ? Eff<RT, Deleter>.Fail(error)
            : Reported(guild, error).Map(_ => (Deleter)new Deleter.Unknown()));

    private static Eff<RT, Unit> Reported(GuildId guild, Error error) =>
        error is Forbidden
            ? from _ in Tagged("forbidden")
              from __ in Log<RT>.Information(Category, "Could not read the audit log in guild {GuildId}: {Reason}",
                  guild.Value, error.Message)
              from ___ in Boundary<RT>.Quietly(GuildIssues<RT>.Report(GuildIssueCatalog.CannotReadAuditLog(guild)),
                  Category, "Could not report the audit log issue to guild {GuildId}", guild.Value)
              select unit
            : from _ in Tagged("failed")
              from __ in Telemetry<RT>.Count(Counter.AttributionFailures,
                  Tags.Of((TelemetryNames.Outcome, Outcome.Classify(error, false).ToString())))
              from ___ in Log<RT>.Information(Category,
                  "Could not read the audit log in guild {GuildId}, so the delete is logged without a deleter: {Reason}",
                  guild.Value, error.Message)
              select unit;

    private static Eff<RT, Unit> Tagged(string attribution) =>
        Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MessageAttribution, attribution)));
}
