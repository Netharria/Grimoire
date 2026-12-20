// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.Moderation.ModSettings;

[Command("ModSettings")]
[Description("Change the settings of the Moderation Module.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed class ModSettingsCommands(CommandRunner runner)
{
    /// <summary>Shows the moderation settings, including whether the module is on. Runs while the module is off.</summary>
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current moderation settings for this server.")]
    [PrivateReply]
    public Task ViewSettingsAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewModSettings<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("AutoPardon")]
    [ModuleGate(Module.Moderation)]
    [Description("Updates how long till sins are automatically pardoned. 0 goes back to the default.")]
    public Task AutoPardonAsync(
        CommandContext ctx,
        [Parameter("duration_type")] [Description("Select whether the duration will be in days, months or years")]
        Duration durationType,
        [MinMaxValue(0, int.MaxValue)]
        [Parameter("duration_amount")]
        [Description("The amount of time before sins are auto pardoned, or 0 for the default (30 years).")]
        int durationAmount)
        => runner.Run(ctx,
            (invocation, call) => AutoPardonRequest.Validate(invocation,
                new AutoPardonInput(call, durationType, durationAmount)),
            SetAutoPardon<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("PublicBanLog")]
    [ModuleGate(Module.Moderation)]
    [Description("Set the public channel to publish ban and unbans to.")]
    public Task BanLogAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description("Select whether to turn log off, use the current channel, or specify a channel.")]
        [SlashChoiceProvider<ChannelPickChoices>]
        ChannelPick option,
        [Parameter("channel")] [Description("The channel to send the logs to.")]
        DiscordChannel? channel = null)
        => runner.Run(ctx,
            (invocation, call) => LogChannelRequest.Validate(invocation,
                new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From)),
                ModerationLogs.PublicBan),
            LogChannelSetting<CommandRuntime>.Set<ModerationConfig>);
}
