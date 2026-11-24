// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>
///     <c>/Ban</c>: the shell (spec 3.3). It copies what the core needs and hands it to the runner. The message-deletion
///     options went (owner, 2026-11-20): a ban deletes none of the user's messages, which was the default.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.BanMembers], [])]
internal sealed class Ban(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Ban")]
    [Description("Bans a user from the server.")]
    public Task BanAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to ban.")]
        DiscordUser user,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason for the ban. This can be updated later with the 'Reason' command.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation => BanRequest.Validate(invocation,
                new BanInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user), reason)),
            BanUser<CommandRuntime>.Run);
}

/// <summary><c>/Unban</c>: the shell (spec 3.3).</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.BanMembers], [])]
internal sealed class Unban(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unban")]
    [Description("Unbans a user from the server.")]
    public Task UnbanAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to unban.")]
        DiscordUser user)
        => runner.Run(ctx,
            invocation => UnbanRequest.Validate(invocation,
                new UnbanInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user))),
            UnbanUser<CommandRuntime>.Run);
}
