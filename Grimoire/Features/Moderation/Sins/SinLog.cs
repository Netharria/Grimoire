// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>The slash option's choices, unchanged from before the port.</summary>
public enum SinQueryType
{
    Warn,
    Mute,
    Ban,
    Kick,
    All,
    Mod
}

/// <summary>
///     How much of the log to list (spec 3.6, OQ-3): <c>Recent</c> lists the sins inside the auto-pardon window and
///     sums up the rest in one line; <c>Full</c> lists every sin. Text parses it ignoring case
///     (<c>!sinlog all @user full</c>).
/// </summary>
public enum SinLogRange
{
    Recent,
    Full
}

/// <summary>
///     Open to every member: a moderator's reply is public, a member's private, and a member's text command gets its
///     log by DM (C11, spec 1.2). A member sees only their own log.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
internal sealed class SinLog(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("SinLog")]
    [Description("Looks up the sin logs for the provided user.")]
    public Task SinLogAsync(
        CommandContext ctx,
        [Parameter("type")] [Description("The type of logs to look up.")]
        SinQueryType sinQueryType,
        [Parameter("user")] [Description("The user to look up the logs for. Leave blank for self.")]
        DiscordUser? user = null,
        [Parameter("show")]
        [Description("Recent: sins inside the auto-pardon window, the rest summed up. Full: every sin.")]
        SinLogRange show = SinLogRange.Recent)
        => runner.Run(ctx,
            invocation => Eff<CommandRuntime, Privacy>.Pure(SinLogRequest.PrivacyOf(invocation)),
            invocation => SinLogRequest.Validate(invocation,
                new SinLogInput(sinQueryType, Optional(user).Map(UserSnapshot.From), show,
                    UserSnapshot.From(ctx.User))),
            ShowSinLog<CommandRuntime>.Run);
}

/// <summary>What the shell copies: the options, and the invoker for a log with no user given.</summary>
public sealed record SinLogInput(SinQueryType Type, Option<UserSnapshot> User, SinLogRange Range, UserSnapshot Invoker);

/// <summary>What /SinLog asks the database for (SIN-3): a user's sins, or a moderator's counts.</summary>
public abstract record SinLogQuery
{
    private SinLogQuery()
    {
    }

    /// <summary>The <c>grimoire.sinlog.query</c> tag.</summary>
    public abstract string Tag { get; }

    /// <summary>The one switch over the option. The enum guard arm stays (T-4).</summary>
    [Pure]
    public static SinLogQuery Of(SinQueryType type) => type switch
    {
        SinQueryType.Warn => new Sins(SinType.Warn),
        SinQueryType.Mute => new Sins(SinType.Mute),
        SinQueryType.Ban => new Sins(SinType.Ban),
        SinQueryType.Kick => new Sins(SinType.Kick),
        SinQueryType.All => new Sins(None),
        SinQueryType.Mod => new ModeratorCounts(),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    /// <summary>The sins a user received; None for every type.</summary>
    public sealed record Sins(Option<SinType> Type) : SinLogQuery
    {
        public override string Tag => this.Type.Match(type => type.ToString().ToLowerInvariant(), () => "all");
    }

    /// <summary>The sins a moderator issued, counted by type, all time (Q34).</summary>
    public sealed record ModeratorCounts : SinLogQuery
    {
        public override string Tag => "mod";
    }
}

public sealed record SinLogRequest
{
    public const string OthersLogsRefused = "You do not have permission to view other users' logs.";

    private SinLogRequest(GuildId guild, UserSnapshot target, SinLogQuery query, SinLogRange range,
        DateTimeOffset at)
    {
        this.Guild = guild;
        this.Target = target;
        this.Query = query;
        this.Range = range;
        this.At = at;
    }

    public GuildId Guild { get; }
    public UserSnapshot Target { get; }
    public SinLogQuery Query { get; }

    /// <summary>Ignored for <see cref="SinLogQuery.ModeratorCounts" />, which counts all time anyway.</summary>
    public SinLogRange Range { get; }

    /// <summary>The time every standing in the log is computed at, so every line agrees.</summary>
    public DateTimeOffset At { get; }

    /// <summary>A moderator's reply is public; a member's is private, by DM when run as text (C11).</summary>
    [Pure]
    public static Privacy PrivacyOf(Invocation invocation) =>
        invocation.IsModerator ? Privacy.Public : Privacy.PrivateByDirectMessage;

    /// <summary>Pure. No user is the invoker; a member asking for someone else's log is refused.</summary>
    [Pure]
    public static Validation<Error, SinLogRequest> Validate(Invocation invocation, SinLogInput input)
    {
        var target = input.User.IfNone(input.Invoker);
        return (GuildOf(invocation), CanView(invocation, target))
            .Apply((guild, _) => new SinLogRequest(guild, target, SinLogQuery.Of(input.Type), input.Range,
                invocation.CreatedAt))
            .As();
    }

    private static Validation<Error, GuildId> GuildOf(Invocation invocation) =>
        invocation.Guild.Match(
            Some: Success<Error, GuildId>,
            None: () => Fail<Error, GuildId>(new Invalid(ModeratorCall.NotInAGuild)));

    private static Validation<Error, UserId> CanView(Invocation invocation, UserSnapshot target) =>
        invocation.IsModerator || target.Id == invocation.User
            ? Success<Error, UserId>(target.Id)
            : Fail<Error, UserId>(new Forbidden(OthersLogsRefused));
}

/// <summary>What one /SinLog lists, and what it only counts (spec 3.6, OQ-3). Pure.</summary>
public sealed record SinLogView(Seq<SinLogEntry> Listed, SinCounts Older, bool HasAny)
{
    /// <summary>
    ///     <c>Recent</c> lists the sins inside the window, whatever their pardon, and counts the rest by type; <c>Full</c>
    ///     lists every sin with its standing, so an old pardoned sin shows as pardoned (DD-1).
    /// </summary>
    [Pure]
    public static SinLogView Of(Seq<SinRecord> sins, AutoPardonWindow window, DateTimeOffset now, SinLogRange range)
    {
        var entries = sins.Map(sin => new SinLogEntry(sin, SinStanding.Of(sin, window, now)));
        return range is SinLogRange.Full
            ? new SinLogView(entries, SinCounts.Empty, !sins.IsEmpty)
            : new SinLogView(entries.Filter(entry => window.Covers(entry.Sin.At, now)),
                SinCounts.Of(sins.Filter(sin => !window.Covers(sin.At, now)).Map(sin => sin.Type)), !sins.IsEmpty);
    }
}

/// <summary>A listed sin and where it stands.</summary>
public sealed record SinLogEntry(SinRecord Sin, SinStanding Standing);

public static class ShowSinLog<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SinLogRequest request) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.SinLogQuery, request.Query.Tag),
            (TelemetryNames.SinLogShow, request.Range.ToString().ToLowerInvariant())))
        from reply in Show(request)
        select reply;

    private static Eff<RT, Reply> Show(SinLogRequest request) => request.Query switch
    {
        SinLogQuery.ModeratorCounts => Counts(request),
        SinLogQuery.Sins sins => Log(request, sins.Type),
        _ => throw new UnreachableException($"Unhandled sin log query {request.Query}.")
    };

    private static Eff<RT, Reply> Counts(SinLogRequest request) =>
        Db<RT>.Query<SinSql.CountRow>(SinSql.CountsByModerator(request.Guild, new ModeratorId(request.Target.Id.Value)))
            .Map(rows => Reply.Of(SinEmbeds.ModeratorCounts(request.Target,
                SinCounts.Of(rows.Map(row => row.ToCount())))));

    private static Eff<RT, Reply> Log(SinLogRequest request, Option<SinType> type) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Guild)
        from rows in Db<RT>.Query<SinSql.SinRow>(SinSql.ForUser(request.Guild, request.Target.Id, type))
        from view in ViewOf(request, config, rows)
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.SinLogLines, view.Listed.Count)))
        select SinEmbeds.Log(request.Target, view);

    private static Eff<RT, SinLogView> ViewOf(SinLogRequest request, ModerationConfig config, Seq<SinSql.SinRow> rows) =>
        Eff<RT, SinLogView>.Pure(SinLogView.Of(rows.Map(row => row.ToRecord()), config.AutoPardon, request.At,
            request.Range));
}
