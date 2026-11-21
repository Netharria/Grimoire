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

namespace Grimoire.Features.Moderation.Kick;

/// <summary><c>/Kick</c>: the shell (spec 3.3). It copies what the core needs and hands it to the runner.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.KickMembers)]
[RequirePermissions([DiscordPermission.KickMembers], [])]
internal sealed class Kick(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Kick")]
    [Description("Kick a member from the server.")]
    public Task KickAsync(CommandContext ctx,
        [Parameter("member")] [Description("The member to kick.")]
        DiscordMember member,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the kick.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation => KickRequest.Validate(invocation,
                new KickInput(MemberSnapshot.From(member), ActingMembers.From(ctx), ctx.RequiredGuild.Name, reason)),
            KickMember<CommandRuntime>.Run);
}
