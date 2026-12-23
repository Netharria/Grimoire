// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.ModSettings;

internal partial class ModSettingsCommands
{
    /// <summary>Shows the moderation settings, including whether the module is on. Runs while the module is off.</summary>
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current moderation settings for this server.")]
    [PrivateReply]
    public Task ViewSettingsAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewModSettings<CommandRuntime>.Run
        );
}

/// <summary>
///     <c>/ModSettings View</c>: whether the module is on, the auto pardon window, the public ban log and the mute
///     role.
/// </summary>
public static class ViewModSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, Module.Moderation)
        from moderation in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from banLog in ChannelLine<RT>.Of(moderation.PublicModerationLogChannel)
        from muteRole in MuteRoleLookup<RT>.Of(call.Guild, moderation.MuteRole)
        select ViewModSettings.Render(enabled, moderation.AutoPardon, banLog, muteRole);
}

public static class ViewModSettings
{
    [Pure]
    public static Reply Render(
        bool enabled,
        AutoPardonWindow window,
        ChannelLine banLog,
        MuteRoleState muteRole
    ) =>
        Reply.Of(
            GrimoireColor.Purple,
            $"**Module Enabled:** {enabled}\n"
                + $"**Auto pardon after:** {AutoPardonText.Of(window.Length)}\n"
                + $"**Public ban log:** {ChannelLine.Text(banLog)}\n"
                + $"**Mute role:** {MuteRoleLookup.Text(muteRole)}",
            Title
        );

    public const string Title = "Moderation settings";
}
