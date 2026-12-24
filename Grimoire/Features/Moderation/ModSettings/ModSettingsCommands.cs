// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.ModSettings;

[Command("ModSettings")]
[Description("Change the settings of the Moderation Module.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed partial class ModSettingsCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("PublicBanLog")]
    [ModuleGate(Module.Moderation)]
    [Description("Set the public channel to publish ban and unbans to.")]
    public Task BanLogAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description(
            "Select whether to turn log off, use the current channel, or specify a channel."
        )]
        [SlashChoiceProvider<ChannelPickChoices>]
            ChannelPick option,
        [Parameter("channel")]
        [Description("The channel to send the logs to.")]
            DiscordChannel? channel = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                LogChannelRequest.Validate(
                    invocation,
                    new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From)),
                    ModerationLogs.PublicBan
                ),
            LogChannelSetting<CommandRuntime>.Set<ModerationConfig>
        );
}

/// <summary>The moderation settings' one log of their own: the public ban log.</summary>
public static class ModerationLogs
{
    public static LogChannelKind PublicBan =>
        LogChannelKind.For(
            GuildLogType.PublicModeration,
            "the public ban log",
            GrimoireColor.Purple
        );
}
