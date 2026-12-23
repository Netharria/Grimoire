// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Capabilities;

/// <summary>
///     The answer capability for one interaction. Nothing it sends is retried: an answer is the interaction's first
///     response, and a refusal after one is a follow-up. Exceptions become error cases through
///     <see cref="DiscordErrors" />.
/// </summary>
internal sealed class LiveInteractionIO(DiscordInteraction interaction) : IInteractionIO
{
    public IO<Unit> Answer(Answer answer) => Call("Discord.Answer", async () =>
        {
            switch (answer)
            {
                case Answer.Modal(var form):
                    await interaction.CreateResponseAsync(
                        DiscordInteractionResponseType.Modal,
                        form
                    );
                    break;
                case Answer.Private(var message):
                    await interaction.CreateResponseAsync(
                        DiscordInteractionResponseType.ChannelMessageWithSource,
                        message.AsEphemeral()
                    );
                    break;
                case Answer.Update(var message)
                    when interaction.Message?.Flags?.HasFlag(DiscordMessageFlags.Ephemeral)
                        is not true:
                    await interaction.CreateResponseAsync(
                        DiscordInteractionResponseType.ChannelMessageWithSource,
                        message.AsEphemeral()
                    );
                    break;
                case Answer.Update(var message):
                    await interaction.CreateResponseAsync(
                        DiscordInteractionResponseType.UpdateMessage,
                        message
                    );
                    break;
            }
        });

    private static IO<Unit> Call(string name, Func<Task> call) =>
        LiveDiscordIO
            .Attempt(
                new DiscordOperation(
                    name,
                    "answer this interaction",
                    "this interaction's response"
                ),
                async _ =>
                {
                    await call();
                    return unit;
                }
            )
            .Bind(result => result.Match(IO.pure, IO.fail<Unit>));

    public IO<Unit> Refuse(DiscordEmbed embed) => Call("Discord.Refuse", async () =>
        {
            if (interaction.ResponseState is DiscordInteractionResponseState.Unacknowledged)
                await interaction.CreateResponseAsync(
                    DiscordInteractionResponseType.ChannelMessageWithSource,
                    new DiscordInteractionResponseBuilder().AddEmbed(embed).AsEphemeral()
                );
            else
                await interaction.CreateFollowupMessageAsync(
                    new DiscordFollowupMessageBuilder().AddEmbed(embed).AsEphemeral()
                );
        });
}
