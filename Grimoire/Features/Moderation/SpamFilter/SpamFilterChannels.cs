// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.EventArgs;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     <c>/SpamFilter</c>: the shell. Channels opens the channel rules editor (as text, a launcher); View replies.
///     Both need Manage Channels and the AntiSpam module.
/// </summary>
[Command("SpamFilter")]
[RequireGuild]
[ModuleGate(Module.AntiSpam)]
internal sealed class SpamFilterCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Channels")]
    [Description("Choose the channels the spam filter always or never checks.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageChannels)]
    public Task ChannelsAsync(CommandContext ctx)
        => runner.Open(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            call => OpenChannelRules<CommandRuntime>.Run(SpamFilterChannels.Rules, call),
            call => EditorLauncher.Of("Spam filter channels",
                $"{MentionText.Of(call.Acting.Moderator)} asked to edit them.", SpamFilterChannels.Rules.Open,
                "✏️ Open the editor"));

    [UsedImplicitly]
    [Command("View")]
    [Description("Views the spam filter's channel rules.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageChannels)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewSpamFilterOverrides<CommandRuntime>.Run);
}

/// <summary>The spam filter's channel rules: Never filter and Always filter.</summary>
public static class SpamFilterChannels
{
    public static ChannelRuleSet<SpamFilterOverrides> Rules { get; } = new(
        "spam",
        "spam_channels",
        "Spam filter · channels",
        "Messages are checked for spam everywhere unless a rule below says otherwise.",
        new RuleWords("spam filter", "✖ Never filter", "✔ Always filter", "filtered", "not filtered"),
        Module.AntiSpam,
        DiscordPermission.ManageChannels,
        overrides => overrides.Channels.Map(Of),
        (overrides, channel, option) => overrides.With(channel, option.Map(Of)));

    [System.Diagnostics.Contracts.Pure]
    public static RuleOption Of(SpamFilterOverrideOption option) =>
        option is SpamFilterOverrideOption.AlwaysFilter ? RuleOption.Always : RuleOption.Never;

    [System.Diagnostics.Contracts.Pure]
    public static SpamFilterOverrideOption Of(RuleOption option) =>
        option is RuleOption.Always ? SpamFilterOverrideOption.AlwaysFilter : SpamFilterOverrideOption.NeverFilter;
}

/// <summary>Answers the spam filter's channel rules editor.</summary>
public sealed class SpamFilterEditorEvents(InteractionRunner runner) : IEventHandler<ComponentInteractionCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, ComponentInteractionCreatedEventArgs eventArgs) =>
        runner.Run(eventArgs, (id, _) => SpamFilterRoutes<GrimoireRuntime>.Of(id));
}

public static class SpamFilterRoutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    [System.Diagnostics.Contracts.Pure]
    public static Option<InteractionRoute<RT>> Of(InteractionId id) =>
        ChannelRuleRoutes<RT>.Of(SpamFilterChannels.Rules, id);
}
