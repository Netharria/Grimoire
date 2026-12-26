// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.Stats;
using Grimoire.Features.Shared.MemberNames;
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
        [Command("Stats")]
        [Description("View usage statistics for a command.")]
        public Task Stats(
            CommandContext ctx,
            [SlashAutoCompleteProvider<CommandNameChoices>]
            [Parameter("name")]
            [Description("The name of the command to view stats for.")]
                CustomCommandName name
        ) =>
            runner.Run(
                ctx,
                invocation =>
                    UsageRequest.Validate(
                        invocation,
                        Optional(ctx.Member).Map(MemberSnapshot.From),
                        Some(name)
                    ),
                ShowStats<CommandRuntime>.Run
            );
    }
}

namespace Grimoire.Features.CustomCommands.Stats
{
    /// <summary><c>/Commands Stats</c>: two reads, after the command is found visible.</summary>
    public static class ShowStats<RT>
        where RT : Has<Eff<RT>, ICommandCatalogIO>,
            Has<Eff<RT>, IDatabaseIO>,
            Has<Eff<RT>, ITelemetryIO>
    {
        public static Eff<RT, Reply> Run(UsageRequest request) =>
            request.Name.Match(
                name => Of(request, name),
                () => Eff<RT, Reply>.Fail(new Invalid("Name the command to show."))
            );

        private static Eff<RT, Reply> Of(UsageRequest request, CustomCommandName name) =>
            from _ in VisibleCommand<RT>.Find(request, name)
            from stats in Db<RT>.QuerySingle<CustomCommandSql.StatsRow>(
                CustomCommandSql.Stats(request.Guild, name, request.At)
            )
            from top in Db<RT>.Query<CustomCommandSql.RankingRow>(
                CustomCommandSql.Ranking(request.Guild, name, ShowStats.TopUsers)
            )
            from popularity in CommandPopularity<RT>.Of(request, name)
            select Reply.Of(ShowStats.Stats(name, stats, top, popularity));
    }

    public static class ShowStats
    {
        /// <summary>The command's uses and its top members, each named by <see cref="MemberName.Of" />.</summary>
        [Pure]
        public static DiscordEmbed Stats(
            CustomCommandName name,
            CustomCommandSql.StatsRow stats,
            Seq<CustomCommandSql.RankingRow> top,
            Option<Popularity> popularity
        ) =>
            new DiscordEmbedBuilder()
                .WithAuthor($"Stats for !{name}")
                .WithColor(GrimoireColor.Purple)
                .AddField("Total Uses", $"{stats.Total}", true)
                .AddField("Last 30 Days", $"{stats.LastMonth}", true)
                .AddField("Last Year", $"{stats.LastYear}", true)
                .AddField(
                    "Last Used",
                    stats.LastUsed is { } lastUsed
                        ? $"<t:{lastUsed.ToUnixTimeSeconds()}:R>"
                        : "Never",
                    true
                )
                .AddField(
                    "Popularity",
                    popularity.Match(place => place.Text, () => "Not ranked until used"),
                    true
                )
                .AddField(
                    "Top Users",
                    top.IsEmpty ? "No usage data yet." : CustomCommandEmbeds.Lines(top)
                )
                .Build();

        public const int TopUsers = 3;
    }
}
