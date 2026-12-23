// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Ignores;

internal partial class IgnoreCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("Displays the XP channel rules, and the ignored roles and users.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewIgnores<CommandRuntime>.Run
        );
}

/// <summary><c>/Ignore View</c>: the channel rules as the editor's tree, then the ignored roles and users.</summary>
public static class ViewIgnores<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from exclusions in Settings<RT>.Read<XpExclusions>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        let rules = ChannelRuleTree.Of(XpIgnoreEditors.Channels.Rules(exclusions), layout)
        select ViewIgnores.Render(
            exclusions,
            rules.Lines.Map(line => ChannelRulesView.Line(line, XpIgnoreEditors.Channels.Words))
        );
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewIgnores
{
    public const string Title = "XP channel rules, ignored roles and users";
    public const string Empty =
        "This server has no XP channel rules, and ignores no roles or users.";

    /// <summary>
    ///     <c>/Ignore View</c>: a section each for the channel rules (<paramref name="channelRules" />, as the editor's
    ///     tree shows them), roles and users, by id, leaving out empty ones.
    /// </summary>
    [Pure]
    public static Reply Render(XpExclusions exclusions, Seq<string> channelRules)
    {
        var sections = Seq(
                Section("Channels", channelRules, line => line),
                Section("Roles", exclusions.Roles.OrderBy(id => id.Value), MentionText.Of),
                Section("Users", exclusions.Members.OrderBy(id => id.Value), id =>
                    MentionText.Of(id)
                )
            )
            .Filter(section => !section.IsEmpty);
        return sections.IsEmpty
            ? Reply.Of(GrimoireColor.DarkPurple, Empty, Title)
            : Reply.Pages(
                GrimoireColor.DarkPurple,
                Title,
                TextPages
                    .Of(toSeq(sections.SelectMany(section => section.Append("\n")).ToArray()))
                    .Map(page => page.TrimEnd('\n'))
            );
    }

    [Pure]
    private static Seq<string> Section<T>(
        string heading,
        IEnumerable<T> ids,
        Func<T, string> mention
    )
    {
        var lines = toSeq(ids.Select(id => mention(id) + "\n").ToArray());
        return lines.IsEmpty ? [] : toSeq(lines.Prepend($"**{heading}**\n").ToArray());
    }
}
