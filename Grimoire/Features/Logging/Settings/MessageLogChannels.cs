// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.EventArgs;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Logging.Settings;

public partial class LogSettingsCommands
{
    public partial class Message
    {
        /// <summary><c>/Log Message Channels</c>: the channel rules editor; as text, a launcher.</summary>
        [UsedImplicitly]
        [Command("Channels")]
        [ModuleGate(Module.MessageLog)]
        [Description("Choose the channels whose messages are always or never logged.")]
        public Task ChannelsAsync(CommandContext ctx)
            => runner.Open(ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                call => OpenChannelRules<CommandRuntime>.Run(MessageLogChannels.Rules, call),
                call => EditorLauncher.Of("Message log channels",
                    $"{MentionText.Of(call.Acting.Moderator)} asked to edit them.", MessageLogChannels.Rules.Open,
                    "✏️ Open the editor"));

        /// <summary><c>/Log Message ViewChannels</c>: the channel rules as the editor's tree.</summary>
        [UsedImplicitly]
        [Command("ViewChannels")]
        [ModuleGate(Module.MessageLog)]
        [Description("View the channels whose messages are always or never logged.")]
        public Task ViewChannelsAsync(CommandContext ctx)
            => runner.Run(ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                ViewMessageLogChannels<CommandRuntime>.Run);
    }
}

/// <summary>The message log's channel rules: Never log and Always log.</summary>
public static class MessageLogChannels
{
    public const string Title = "Message log channel rules";

    public static ChannelRuleSet<MessageLogOverrides> Rules { get; } = new(
        "mlog",
        "log_channels",
        "Message log · channels",
        "Messages are logged everywhere unless a rule below says otherwise.",
        new RuleWords("message log", "✖ Never log", "✔ Always log", "logged", "not logged"),
        Module.MessageLog,
        DiscordPermission.ManageGuild,
        overrides => overrides.Channels.Map(Of),
        (overrides, channel, option) => overrides.With(channel, option.Map(Of)));

    [System.Diagnostics.Contracts.Pure]
    public static RuleOption Of(MessageLogOverrideOption option) =>
        option is MessageLogOverrideOption.AlwaysLog ? RuleOption.Always : RuleOption.Never;

    [System.Diagnostics.Contracts.Pure]
    public static MessageLogOverrideOption Of(RuleOption option) =>
        option is RuleOption.Always ? MessageLogOverrideOption.AlwaysLog : MessageLogOverrideOption.NeverLog;

    /// <summary>The tree's lines, paged, or "None" without rules.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static Reply Render(ChannelRuleTree tree) =>
        Reply.Pages(GrimoireColor.Purple, Title, tree.Lines.IsEmpty
            ? ["None"]
            : TextPages.Of(tree.Lines.Map(line => ChannelRulesView.Line(line, Rules.Words) + "\n")));
}

public static class ViewMessageLogChannels<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from overrides in Settings<RT>.Read<MessageLogOverrides>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        select MessageLogChannels.Render(ChannelRuleTree.Of(MessageLogChannels.Rules.Rules(overrides), layout));
}

/// <summary>Answers the message log's channel rules editor.</summary>
public sealed class MessageLogEditorEvents(InteractionRunner runner)
    : IEventHandler<ComponentInteractionCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, ComponentInteractionCreatedEventArgs eventArgs) =>
        runner.Run(eventArgs, (id, _) => ChannelRuleRoutes<GrimoireRuntime>.Of(MessageLogChannels.Rules, id));
}
