// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Attributes;

/// <summary>
///     The module gate for commands that haven't been ported yet. Ported commands use <c>[ModuleGate]</c>, which the
///     runner enforces (spec 3.1, section 2.4). Phase 5 deletes this.
/// </summary>
internal sealed class RequireModuleEnabledAttribute(Module module) : ContextCheckAttribute
{
    public readonly Module Module = module;
}

internal sealed partial class RequireModuleEnabledCheck : IContextCheck<RequireModuleEnabledAttribute>
{
    internal const string Disabled = "This module is disabled in this server.";

    /// <summary>KI-105: a failed lookup isn't "disabled". With fail-safe, only a guild not seen since startup gets this.</summary>
    internal const string Unreadable = "Could not load this server's settings. Please try again later.";

    public async ValueTask<string?> ExecuteCheckAsync(RequireModuleEnabledAttribute attribute, CommandContext context)
    {
        if (context.Guild is null)
            return "This command can only be used in a server.";
        var settingsModule = context.ServiceProvider.GetRequiredService<SettingsModule>();
        var result = await settingsModule.IsModuleEnabled(attribute.Module, context.Guild.GetGuildId());
        return Answer(result, error => LogUnreadable(
            context.ServiceProvider.GetRequiredService<ILogger<RequireModuleEnabledCheck>>(),
            attribute.Module, context.Guild.Id, error.Message));
    }

    /// <summary>The check's answer: null to pass. <paramref name="unreadable" /> runs only for a failed lookup.</summary>
    internal static string? Answer(Fin<bool> enabled, Action<Error> unreadable)
        => enabled.Match(
            Succ: on => on ? null : Disabled,
            Fail: error =>
            {
                unreadable(error);
                return Unreadable;
            });

    [LoggerMessage(LogLevel.Warning, "Could not check whether {Module} is on in guild {GuildId}: {Reason}")]
    private static partial void LogUnreadable(ILogger logger, Module module, ulong guildId, string reason);
}
