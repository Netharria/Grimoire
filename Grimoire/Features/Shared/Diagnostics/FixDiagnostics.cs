// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    [JetBrains.Annotations.UsedImplicitly]
    [Command("Fix")]
    [Description("Updates channel permissions so mutes and locks work everywhere the bot can change them.")]
    [ModuleGate(Module.Moderation)]
    [PrivateReply]
    public Task FixAsync(CommandContext ctx)
        => runner.Run(ctx,
            invocation => ModeratorCall.Of(invocation, ModeratorCallInput.From(ctx)),
            FixDiagnostics<CommandRuntime>.Run);
}

/// <summary>
///     <c>/Diagnostics Fix</c>: reads the server again, then carries out the plan <c>/Diagnostics Check</c> reports,
///     and replies with what it did and what's left. A failed read fails the command before anything is written.
/// </summary>
public static class FixDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IGuildLogIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from _ in Command<RT>.Progress(FixEmbeds.Title, DiagnosticsEmbeds.Reading)
        from layout in Discord<RT>.GetLayout(call.Guild)
        from config in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from ignores in Settings<RT>.Read<DiagnosticsIgnoreList>(call.Guild)
        from outcome in ApplyFix<RT>.Run(call, layout, Optional(config.MuteRole), ignores, FixEmbeds.Fix)
        select FixEmbeds.Reply(outcome);
}
