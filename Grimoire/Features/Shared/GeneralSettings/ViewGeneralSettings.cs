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
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.GeneralSettings;

internal partial class GeneralSettingsCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current general settings for this server.")]
    [PrivateReply]
    public Task ViewAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewGeneralSettings<CommandRuntime>.Run
        );
}

/// <summary><c>/GeneralSettings View</c>: the moderation log and the user command channel.</summary>
public static class ViewGeneralSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from general in Settings<RT>.Read<GeneralConfig>(call.Guild)
        from modLog in ChannelLine<RT>.Of(general.ModerationLogChannel)
        from commands in ChannelLine<RT>.Of(general.UserCommandChannel)
        select ViewGeneralSettings.Render(modLog, commands);
}

public static class ViewGeneralSettings
{
    [Pure]
    public static Reply Render(ChannelLine modLog, ChannelLine commands) =>
        Reply.Of(
            GrimoireColor.Purple,
            $"**Moderation log:** {ChannelLine.Text(modLog)}\n**User command channel:** {ChannelLine.Text(commands)}",
            Title
        );

    public const string Title = "General settings";
}
