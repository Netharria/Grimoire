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

namespace Grimoire.Features.Moderation.Warn;

/// <summary>
///     <c>/Warn</c>: the shell (spec 3.2). It copies what the core needs and hands it to the runner. Channel-level on
///     purpose, so channel-only moderators can warn: no guild-wide gate.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions([], [DiscordPermission.ManageMessages])]
internal sealed class Warn(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Warn")]
    [Description("Issue a warning to the user.")]
    public Task WarnAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to warn.")]
        DiscordUser user,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the warn.")]
        string reason)
        => runner.Run(ctx,
            invocation => WarnRequest.Validate(invocation,
                new WarnInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user), reason)),
            WarnUser<CommandRuntime>.Run);
}
