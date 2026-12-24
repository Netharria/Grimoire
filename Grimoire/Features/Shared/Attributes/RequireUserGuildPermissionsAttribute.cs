// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;

namespace Grimoire.Features.Shared.Attributes;

internal sealed class RequireUserGuildPermissionsCheck
    : IContextCheck<RequireUserGuildPermissionsAttribute>
{
    public ValueTask<string?> ExecuteCheckAsync(
        RequireUserGuildPermissionsAttribute attribute,
        CommandContext context
    ) =>
        ValueTask.FromResult<string?>(
            context.Member switch
            {
                null => "This command can only be used in a server.",
                { Permissions: var permissions }
                    when permissions.HasPermission(attribute.Permissions) => null,
                _ => "You do not have the required permissions to use this command.",
            }
        );
}

/// <summary>Restricts the command to members with the given guild permissions.</summary>
/// <param name="permissions">The permissions required to run the command.</param>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
internal sealed class RequireUserGuildPermissionsAttribute(DiscordPermission permissions)
    : ContextCheckAttribute
{
    /// <summary>The permissions required to run the command.</summary>
    public DiscordPermission Permissions { get; } = permissions;
}
