// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.TextCommands;

namespace Grimoire.Extensions;

public static class CommandContextExtension
{
    extension(CommandContext ctx)
    {
        /// <summary>
        ///     The guild the command ran in, for commands under <c>[RequireGuild]</c>. Throws
        ///     <see cref="InvariantViolationException" /> when the command ran outside a guild.
        /// </summary>
        public DiscordGuild RequiredGuild
            => ctx.Guild ?? throw new InvariantViolationException(
                $"{ctx.Command.FullName} ran outside a guild; it needs [RequireGuild].");

        /// <summary>The member who ran the command. The same contract as <c>RequiredGuild</c>.</summary>
        public DiscordMember RequiredMember
            => ctx.Member ?? throw new InvariantViolationException(
                $"{ctx.Command.FullName} ran outside a guild; it needs [RequireGuild].");

        /// <summary>
        ///     Defers a reply only the invoker sees. A text command defers as usual.
        /// </summary>
        public ValueTask DeferPrivateAsync()
            => ctx is SlashCommandContext slashContext
                ? slashContext.DeferResponseAsync(true)
                : ctx.DeferResponseAsync();

        public ValueTask ReplyAsync(DiscordColor? color = null,
            string message = "",
            string title = "",
            string footer = "",
            DiscordEmbed? embed = null,
            DateTime? timeStamp = null,
            bool ephemeral = false)
        {
            embed ??= BuildReplyEmbed(color, message, title, footer, timeStamp);

            return ctx switch
            {
                SlashCommandContext
                    {
                        Interaction.ResponseState: DiscordInteractionResponseState.Unacknowledged
                    } slashCommandContext
                    => slashCommandContext.RespondAsync(embed, ephemeral),
                TextCommandContext { Response: null }
                    => ctx.RespondAsync(embed),
                _ => DiscordRetryPolicy.RetryDiscordRead(async _ => { await ctx.EditResponseAsync(embed); })
            };
        }

        [Pure]
        public ChannelId GetChannelId() => new(ctx.Channel.Id);
    }

    private static DiscordEmbed BuildReplyEmbed(DiscordColor? color, string message, string title = "",
        string footer = "", DateTime? timeStamp = null)
        => new DiscordEmbedBuilder()
            .WithColor(color ?? GrimoireColor.Purple)
            .WithAuthor(title)
            .WithDescription(message)
            .WithFooter(footer)
            .WithTimestamp(timeStamp ?? DateTime.UtcNow)
            .Build();
}
