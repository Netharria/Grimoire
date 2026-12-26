// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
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
    [Command("UserCommands")]
    [Description("Set the channel where some commands are visible for non moderators.")]
    public Task SetUserCommandChannelAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description(
            "Select whether to turn it off, use the current channel, or specify a channel."
        )]
        [SlashChoiceProvider<ChannelPickChoices>]
            ChannelPick option,
        [Parameter("channel")]
        [Description("The channel where members' commands are answered publicly.")]
            DiscordChannel? channel = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                UserCommandChannelRequest.Validate(
                    invocation,
                    new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From))
                ),
            SetUserCommandChannel<CommandRuntime>.Run
        );
}

/// <summary>A user command channel change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record UserCommandChannelRequest
{
    public const string Name = "the user command channel";

    private UserCommandChannelRequest(ModeratorCall call, ChannelChoice choice)
    {
        this.Call = call;
        this.Choice = choice;
    }

    public ModeratorCall Call { get; }
    public ChannelChoice Choice { get; }

    /// <summary>Pure and applicative: the call, and the option read with its channel.</summary>
    [Pure]
    public static Validation<Error, UserCommandChannelRequest> Validate(
        Invocation invocation,
        LogChannelInput input
    ) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            ChannelChoice.Of(input.Pick, input.Picked, invocation.Channel)
        )
            .Apply((call, choice) => new UserCommandChannelRequest(call, choice))
            .As();
}

/// <summary>
///     Points the user command channel at a channel that holds messages, or turns it off. The bot's permissions there
///     aren't checked.
/// </summary>
public static class SetUserCommandChannel<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(UserCommandChannelRequest request) =>
        from target in LogChannelSetting<RT>.Chosen(request.Call, request.Choice, Holds)
        from write in Settings<RT>.Update<GeneralConfig>(request.Call, general =>
            Fin.Succ(
                general with
                {
                    UserCommandChannel = target.Map(channel => channel.Id).ToNullable(),
                }
            )
        )
        select LogChannelSetting.Render(
            request.Call,
            UserCommandChannelRequest.Name,
            GrimoireColor.Purple,
            target,
            write.Match(_ => true, () => false)
        );

    private static Eff<RT, ChannelSnapshot> Holds(ChannelSnapshot channel) =>
        Effect.Validated<RT, ChannelSnapshot>(ChannelChoice.HoldsMessages(channel));
}
