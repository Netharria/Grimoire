// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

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

namespace Grimoire.Features.Moderation.SpamFilter;

internal partial class SpamFilterCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("Views the spam filter's channel rules.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageChannels)]
    public Task ViewAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewSpamFilterOverrides<CommandRuntime>.Run
        );
}

/// <summary><c>/SpamFilter View</c>: the channel rules as the editor's tree.</summary>
public static class ViewSpamFilterOverrides<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from overrides in Settings<RT>.Read<SpamFilterOverrides>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        select ViewSpamFilterOverrides.Render(
            ChannelRuleTree.Of(SpamFilterChannels.Rules.Rules(overrides), layout)
        );
}

public static class ViewSpamFilterOverrides
{
    /// <summary>The tree's lines, paged, or "None" without rules.</summary>
    [Pure]
    public static Reply Render(ChannelRuleTree tree) =>
        Reply.Pages(
            GrimoireColor.Purple,
            Title,
            tree.Lines.IsEmpty
                ? ["None"]
                : TextPages.Of(
                    tree.Lines.Map(line =>
                        ChannelRulesView.Line(line, SpamFilterChannels.Rules.Words) + "\n"
                    )
                )
        );

    public const string Title = "Spam filter channel rules";
}
