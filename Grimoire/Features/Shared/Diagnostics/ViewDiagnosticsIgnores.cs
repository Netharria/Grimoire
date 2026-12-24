// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    internal sealed partial class IgnoreCommands
    {
        [UsedImplicitly]
        [Command("View")]
        [Description("Shows the roles and members the diagnostics leave out.")]
        public Task ViewAsync(CommandContext ctx) =>
            runner.Run(
                ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                ViewDiagnosticsIgnores<CommandRuntime>.Run
            );
    }
}

/// <summary>
///     <c>/Diagnostics Ignore View</c>: the list, with roles Discord has deleted left out, as pages. Members stay, in
///     the server or not.
/// </summary>
public static class ViewDiagnosticsIgnores<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from ignores in Settings<RT>.Read<DiagnosticsIgnoreList>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        select ViewDiagnosticsIgnores.Render(ignores, layout);
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewDiagnosticsIgnores
{
    /// <summary>The ignored roles that still exist, in the server's order, and every ignored member, by id.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static Reply Render(DiagnosticsIgnoreList ignores, GuildLayout layout) =>
        ViewDiagnosticsIgnores.View(
            layout.Roles.Map(role => role.Id).Filter(role => ignores.Roles.Contains(role)),
            toSeq(ignores.Members.OrderBy(member => member.Value))
        );

    /// <summary>Room for field names and values, under Discord's 6,000 for a whole embed with title and footer.</summary>
    private const int MaxFieldTextPerPage = 5500;

    [Pure]
    private static IEnumerable<(string Name, string Value)> Section(
        string name,
        Seq<string> mentions
    ) =>
        TextPages
            .Joined(mentions, MaxFieldLength)
            .DefaultIfEmpty("None")
            .Select(
                (text, index) =>
                    (index == 0 ? name : $"{name} (continued)", text.Replace('\n', ' '))
            );

    [Pure]
    private static IEnumerable<IReadOnlyList<(string Name, string Value)>> PackFields(
        IEnumerable<(string Name, string Value)> fields
    )
    {
        List<(string Name, string Value)> page = [];
        var length = 0;
        foreach (var field in fields)
        {
            var size = field.Name.Length + field.Value.Length;
            if (
                page.Count > 0
                && (page.Count == MaxFieldsPerPage || length + size > MaxFieldTextPerPage)
            )
            {
                yield return page;
                page = [];
                length = 0;
            }

            page.Add(field);
            length += size;
        }

        if (page.Count > 0)
            yield return page;
    }

    private const int MaxFieldLength = 1024;
    private const int MaxFieldsPerPage = 25;

    /// <summary>
    ///     The ignore list as embed fields: Roles, then Members, each split between mentions into "(continued)"
    ///     fields, and the fields split into as many pages as they need.
    /// </summary>
    [Pure]
    public static Reply View(Seq<RoleId> roles, Seq<UserId> members)
    {
        var pages = toSeq(
            PackFields([
                    .. Section("Roles", roles.Map(role => $"<@&{role.Value}>")),
                    .. Section("Members", members.Map(member => $"<@{member.Value}>")),
                ])
                .Select(fields =>
                    fields
                        .Aggregate(
                            new DiscordEmbedBuilder()
                                .WithTitle(ViewDiagnosticsIgnores.IgnoreTitle)
                                .WithColor(GrimoireColor.Purple),
                            (embed, field) => embed.AddField(field.Name, field.Value)
                        )
                        .Build()
                )
        );
        return new Reply(
            pages.Head.IfNone(() =>
                new DiscordEmbedBuilder().WithTitle(ViewDiagnosticsIgnores.IgnoreTitle).Build()
            ),
            pages.Tail,
            None
        );
    }

    public const string IgnoreTitle = "Ignored by the diagnostics";
}
