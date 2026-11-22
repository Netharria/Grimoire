// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     <c>/Lock</c>: the shell (spec 3.5). It copies what the core needs and hands it to the runner. Text reads
///     <c>!lock [#channel] 2h [reason]</c>; slash keeps duration, channel, reason (section 2.1.1).
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions([DiscordPermission.ManageChannels, DiscordPermission.ManageRoles], [DiscordPermission.ManageMessages])]
internal sealed class LockCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Lock")]
    [Description("Locks a channel for a while. As text: !lock [#channel] 2h [reason]")]
    public Task LockAsync(CommandContext ctx,
        [SlashAutoCompleteProvider<DurationAutoCompleteProvider>]
        [Parameter("duration")]
        [Description("How long the lock lasts, such as 10m, 2h or 7d (up to 36500 of a unit).")]
        LockLead duration,
        [ChannelTypes(DiscordChannelType.Text, DiscordChannelType.PublicThread, DiscordChannelType.PrivateThread,
            DiscordChannelType.Category, DiscordChannelType.GuildForum, DiscordChannelType.Voice,
            DiscordChannelType.Stage)]
        [Parameter("channel")]
        [Description("The channel to lock. Current channel if not specified.")]
        // Nullable: DSharpPlus passes null for an optional struct's default, which a plain struct can't take.
        TrailingChannel? channel = null,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the lock.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation =>
            {
                var (target, why) = LockArguments.Assemble(ChannelSnapshot.From(ctx.Channel), duration.Target,
                    channel?.Value ?? default, reason);
                return LockRequest.Validate(invocation,
                    new LockInput(target, ActingMembers.From(ctx), ctx.User.Username, duration.Duration.Value, why));
            },
            LockChannel<CommandRuntime>.Run);
}

/// <summary><c>/Unlock</c>: the shell (spec 3.5). Text reads <c>!unlock [#channel] [reason]</c>.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions([DiscordPermission.ManageChannels, DiscordPermission.ManageRoles], [DiscordPermission.ManageMessages])]
internal sealed class UnlockCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unlock")]
    [Description("Unlocks a channel. As text: !unlock [#channel] [reason]")]
    public Task UnlockAsync(CommandContext ctx,
        [ChannelTypes(DiscordChannelType.Text, DiscordChannelType.PublicThread, DiscordChannelType.PrivateThread,
            DiscordChannelType.Category, DiscordChannelType.GuildForum, DiscordChannelType.Voice,
            DiscordChannelType.Stage)]
        [Parameter("channel")]
        [Description("The channel to unlock. Current channel if not specified.")]
        LeadingChannel? channel = null,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the unlock.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation =>
            {
                var (target, why) = LockArguments.Assemble(ChannelSnapshot.From(ctx.Channel), None,
                    channel?.Value ?? default, reason);
                return UnlockRequest.Validate(invocation,
                    new UnlockInput(target, ActingMembers.From(ctx), ctx.User.Username, why));
            },
            UnlockChannel<CommandRuntime>.Run);
}
