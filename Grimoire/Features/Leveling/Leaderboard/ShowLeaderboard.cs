// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Leaderboard;

/// <summary>
///     <c>/Leaderboard</c>: the server's top fifteen, or fifteen around a member. Text: <c>!leaderboard</c>,
///     <c>!leaderboard me</c>, <c>!leaderboard @user</c>. Public for a moderator or in the user-command channel.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class LeaderboardCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Leaderboard")]
    [Description("Posts the leaderboard for the server.")]
    public Task LeaderboardAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description("Select either to view the top users, your position, or a specific user.")]
        [SlashChoiceProvider<LeaderboardChoices>]
            LeaderboardLead? option = null,
        [Parameter("user")]
        [Description("The user to find on the leaderboard.")]
            DiscordUser? user = null
    ) =>
        runner.Run(
            ctx,
            UserCommandPrivacy<CommandRuntime>.Of,
            invocation =>
                LeaderboardRequest.Validate(
                    invocation,
                    new LeaderboardInput(
                        option ?? LeaderboardLead.Top,
                        Optional(user).Map(given => given.GetUserId())
                    )
                ),
            ShowLeaderboard<CommandRuntime>.Run
        );
}

/// <summary>What the shell copies: the first parameter as read, and slash's user.</summary>
public sealed record LeaderboardInput(LeaderboardLead Lead, Option<UserId> User);

/// <summary>Which page to show: the top, or the page around <see cref="Centre" />.</summary>
public sealed record LeaderboardRequest
{
    /// <summary>
    ///     Pure. Top ignores a user; Me is the invoker; User needs one, from text's word or slash's option.
    /// </summary>
    [Pure]
    public static Validation<Error, LeaderboardRequest> Validate(
        Invocation invocation,
        LeaderboardInput input
    ) =>
        invocation.Guild.Match(
            guild =>
                input.Lead switch
                {
                    { Unreadable: true } => Fail<Error, LeaderboardRequest>(
                        new Invalid(Unreadable)
                    ),
                    { Option: LeaderboardOption.Me } => Success<Error, LeaderboardRequest>(
                        new LeaderboardRequest(guild, invocation.User)
                    ),
                    { Option: LeaderboardOption.User } => (input.Lead.User | input.User).Match(
                        user =>
                            Success<Error, LeaderboardRequest>(new LeaderboardRequest(guild, user)),
                        () => Fail<Error, LeaderboardRequest>(new Invalid(UserMissing))
                    ),
                    _ => Success<Error, LeaderboardRequest>(new LeaderboardRequest(guild, None)),
                },
            () =>
                Fail<Error, LeaderboardRequest>(new Invalid("This command only works in a server."))
        );

    private LeaderboardRequest(GuildId guild, Option<UserId> centre)
    {
        this.Guild = guild;
        this.Centre = centre;
    }

    public GuildId Guild { get; }
    public Option<UserId> Centre { get; }

    public const string UserMissing = "You must specify a user when selecting the 'User' option.";
    public const string Unreadable =
        "Use `!leaderboard`, `!leaderboard me` or `!leaderboard @user`.";
}

/// <summary><c>/Leaderboard</c>: two reads, the names from the history, then the reply.</summary>
public static class ShowLeaderboard<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(LeaderboardRequest request) =>
        from position in Db<RT>.QuerySingle<LeaderboardSql.Position>(
            LeaderboardSql.Find(request.Guild, request.Centre)
        )
        from first in FirstRank(request, position)
        from rows in Db<RT>.Query<LeaderboardSql.Row>(
            LeaderboardSql.Page(request.Guild, first, ShowLeaderboard.PageSize)
        )
        let lines = rows.Map(ShowLeaderboard.Line)
        from _ in LevelingTelemetry<RT>.Named(lines.Map(line => line.Kind))
        select ShowLeaderboard.Render(
            lines.Map(line => line.Text),
            position.Total,
            Optional(position.RefreshedAt)
        );

    private static Eff<RT, long> FirstRank(
        LeaderboardRequest request,
        LeaderboardSql.Position position
    ) =>
        request.Centre.IsSome && position.Rank is null
            ? Eff<RT, long>.Fail(new NotFound(NotRanked))
            : Eff<RT, long>.Pure(LeaderboardWindow.Of(position.Total, Optional(position.Rank)));

    public const string NotRanked = "User not found on the leaderboard";
}

/// <summary>The reply. Pure.</summary>
public static class ShowLeaderboard
{
    public const int PageSize = 15;

    [Pure]
    public static (string Text, MemberNameKind Kind) Line(LeaderboardSql.Row row)
    {
        var (name, kind) = MemberName.Of(
            Optional(row.DisplayName),
            Optional(row.Username),
            row.User
        );
        return ($"**{row.Rank}** {name} **XP:** {row.Xp}", kind);
    }

    /// <summary>
    ///     The page, with the total in the footer. When the ranks have a refresh time, the footer says so and the embed
    ///     carries that time, which Discord shows in each reader's time zone after the footer.
    /// </summary>
    [Pure]
    public static Reply Render(Seq<string> lines, long total, Option<DateTimeOffset> refreshedAt) =>
        Reply.Of(
            new DiscordEmbedBuilder()
                .WithColor(GrimoireColor.DarkPurple)
                .WithTitle("Leaderboard")
                .WithDescription(string.Join('\n', lines))
                .WithFooter(
                    refreshedAt.IsSome
                        ? $"Total Users {total} · Ranks updated"
                        : $"Total Users {total}"
                )
                .WithTimestamp(
                    refreshedAt.Map(at => (DateTimeOffset?)at).IfNone((DateTimeOffset?)null)
                )
                .Build()
        );
}

/// <summary>The page's first rank. Pure.</summary>
public static class LeaderboardWindow
{
    /// <summary>
    ///     1 for the top; otherwise five above the centre, moved up near the bottom so a full page still shows, and
    ///     never below 1.
    /// </summary>
    [Pure]
    public static long Of(long total, Option<long> centreRank) =>
        centreRank.Match(
            rank => Math.Max(1, Math.Min(rank - 5, total - (ShowLeaderboard.PageSize - 1))),
            () => 1L
        );
}
