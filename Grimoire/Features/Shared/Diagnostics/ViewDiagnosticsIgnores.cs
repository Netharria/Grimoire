// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    internal sealed partial class IgnoreCommands
    {
        [JetBrains.Annotations.UsedImplicitly]
        [Command("View")]
        [Description("Shows the roles and members the diagnostics leave out.")]
        public Task ViewAsync(CommandContext ctx)
            => runner.Run(ctx,
                invocation => ModeratorCall.Of(invocation, ModeratorCallInput.From(ctx)),
                ViewDiagnosticsIgnores<CommandRuntime>.Run);
    }
}

/// <summary>
///     <c>/Diagnostics Ignore View</c>: the list, with roles Discord has deleted left out, as pages. Members stay, in
///     the server or not, since one can be ignored before they join.
/// </summary>
public static class ViewDiagnosticsIgnores<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from ignores in Settings<RT>.Read<DiagnosticsIgnoreList>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        select ViewDiagnosticsIgnores.Render(ignores, layout);
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewDiagnosticsIgnores
{
    /// <summary>The ignored roles that still exist, in the server's order, and every ignored member, by id.</summary>
    [Pure]
    public static Reply Render(DiagnosticsIgnoreList ignores, GuildLayout layout) =>
        DiagnosticsEmbeds.View(
            layout.Roles.Map(role => role.Id).Filter(role => ignores.Roles.Contains(role)),
            toSeq(ignores.Members.OrderBy(member => member.Value)));
}
