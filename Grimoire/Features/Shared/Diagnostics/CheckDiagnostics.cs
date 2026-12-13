// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     <c>/Diagnostics</c>: the shell. Every subcommand needs Manage Guild; each action's file declares its own
///     method. Check runs whatever modules are on; the Ignore group is Moderation's.
/// </summary>
[Command("Diagnostics")]
[Description("Checks the server setup for problems that stop the bot from working.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed partial class DiagnosticsCommands(CommandRunner runner)
{
    [JetBrains.Annotations.UsedImplicitly]
    [Command("Check")]
    [Description("Checks whether the bot can do its job in this server: mutes, locks and more.")]
    [PrivateReply]
    public Task CheckAsync(CommandContext ctx)
        => runner.Run(ctx,
            invocation => ModeratorCall.Of(invocation, ModeratorCallInput.From(ctx)),
            CheckDiagnostics<CommandRuntime>.Run);
}

/// <summary>
///     <c>/Diagnostics Check</c>: every module's checks that are on, with their progress shown as they run, then the
///     summary with the whole report attached. A failed read is the generic error: a report from missing settings
///     would look right and be wrong.
/// </summary>
public static class CheckDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        GuildDiagnostics<RT>.Report(call.Guild).Map(DiagnosticsEmbeds.Report);
}
