// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.Leaderboard;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.CustomCommands
{
    public partial class CustomCommandSettings
    {
        [UsedImplicitly]
        [RequireGuild]
        [ModuleGate(Module.Commands)]
        [Command("Leaderboard")]
        [Description("View command usage leaderboard. Omit name for overall rankings.")]
        public Task Leaderboard(
            CommandContext ctx,
            [SlashAutoCompleteProvider<CommandNameChoices>]
            [Parameter("name")]
            [Description(
                "A specific command to see its per-user leaderboard. Leave blank for overall."
            )]
                CustomCommandName? name = null
        ) =>
            runner.Run(
                ctx,
                invocation =>
                    UsageRequest.Validate(
                        invocation,
                        Optional(ctx.Member).Map(MemberSnapshot.From),
                        Optional(name)
                    ),
                ShowCommandLeaderboard<CommandRuntime>.Run
            );
    }
}

namespace Grimoire.Features.CustomCommands.Leaderboard
{
    /// <summary>
    ///     <c>/Commands Leaderboard [name]</c>: the most used commands, leaving out those the member can't see, or one
    ///     command's top members.
    /// </summary>
    public static class ShowCommandLeaderboard<RT>
        where RT : Has<Eff<RT>, ICommandCatalogIO>,
            Has<Eff<RT>, IDatabaseIO>,
            Has<Eff<RT>, ITelemetryIO>
    {
        public static Eff<RT, Reply> Run(UsageRequest request) =>
            request.Name.Match(name => One(request, name), () => Overall(request));

        private static Eff<RT, Reply> One(UsageRequest request, CustomCommandName name) =>
            from _ in VisibleCommand<RT>.Find(request, name)
            from rows in Db<RT>.Query<CustomCommandSql.RankingRow>(
                CustomCommandSql.Ranking(
                    request.Guild,
                    name,
                    ShowCommandLeaderboard.LeaderboardSize
                )
            )
            from popularity in CommandPopularity<RT>.Of(request, name)
            from reply in Shown(
                ShowCommandLeaderboard.Ranking(name, rows, popularity),
                ShowCommandLeaderboard.NotUsedYet(name)
            )
            select reply;

        private static Eff<RT, Reply> Shown(Option<DiscordEmbed> embed, string none) =>
            embed.Match(
                board => Eff<RT, Reply>.Pure(Reply.Of(board)),
                () => Eff<RT, Reply>.Fail(new Invalid(none))
            );

        private static Eff<RT, Reply> Overall(UsageRequest request) =>
            from ranked in CommandPopularity<RT>.Ranked(request)
            from reply in Shown(
                ShowCommandLeaderboard.Overall(ranked),
                ShowCommandLeaderboard.NoneUsedYet
            )
            select reply;
    }

    public static class ShowCommandLeaderboard
    {
        public const string NoneUsedYet = "No commands have been used yet.";

        [Pure]
        public static string NotUsedYet(CustomCommandName name) =>
            $"Command `!{name}` has not been used yet.";

        /// <summary>
        ///     The most used of the <paramref name="ranked" /> commands, at most <see cref="LeaderboardSize" />, with the
        ///     count and uses of all of them in the footer; None when none was used.
        /// </summary>
        [Pure]
        public static Option<DiscordEmbed> Overall(Seq<CustomCommandSql.OverallRow> ranked) =>
            ranked.IsEmpty
                ? None
                : Some(
                    Board(
                        "Command Leaderboard",
                        string.Join(
                            "\n",
                            ranked
                                .Take(LeaderboardSize)
                                .Select(
                                    (row, index) =>
                                        $"**{index + 1}.** `!{row.Name}` — {row.Uses} uses"
                                )
                        ),
                        $"{ranked.Count} commands, {ranked.Sum(row => row.Uses)} uses"
                    )
                );

        private static DiscordEmbed Board(string title, string lines, string footer) =>
            new DiscordEmbedBuilder()
                .WithColor(GrimoireColor.Purple)
                .WithAuthor(title)
                .WithDescription(lines)
                .WithFooter(footer)
                .Build();

        public const int LeaderboardSize = 15;

        /// <summary>
        ///     The command's top members, with its uses and its place among the server's commands in the footer, or None
        ///     when it hasn't been used.
        /// </summary>
        [Pure]
        public static Option<DiscordEmbed> Ranking(
            CustomCommandName name,
            Seq<CustomCommandSql.RankingRow> rows,
            Option<Popularity> popularity
        ) =>
            rows.Head.Map(first =>
                Board(
                    $"Leaderboard for !{name}",
                    CustomCommandEmbeds.Lines(rows),
                    $"{first.AllUses} total uses"
                        + popularity.Match(place => $" · {place.Text}", () => string.Empty)
                )
            );
    }
}
