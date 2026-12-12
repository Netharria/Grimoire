// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Settings.Domain;
using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.Extensions;

public static partial class CommandContextExtension
{
    extension(CommandContext ctx)
    {
        /// <summary>
        ///     Defers a reply only the invoker sees. A text command can't reply privately, so it defers as usual.
        /// </summary>
        public ValueTask DeferPrivateAsync()
            => ctx is SlashCommandContext slashContext
                ? slashContext.DeferResponseAsync(true)
                : ctx.DeferResponseAsync();

        /// <summary>
        ///     Defers the reply, privately when <paramref name="isPrivate" />. False when that can't be done: a text
        ///     command has no private reply.
        /// </summary>
        public async ValueTask<bool> TryDeferAsync(bool isPrivate)
        {
            if (ctx is SlashCommandContext slashContext)
                await slashContext.DeferResponseAsync(isPrivate);
            else if (isPrivate)
                return false;
            else
                await ctx.DeferResponseAsync();
            return true;
        }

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

        /// <summary>Sends another message after the first reply, for answers too long to fit in one.</summary>
        public async ValueTask FollowUpAsync(DiscordColor color, string message, string title, bool ephemeral)
        {
            var embed = BuildReplyEmbed(color, message, title);
            _ = ctx is SlashCommandContext slashCommandContext
                ? await slashCommandContext.FollowupAsync(embed, ephemeral)
                : await ctx.FollowupAsync(embed);
        }

        /// <summary>
        ///     Sends an answer too long for one message: the first page is the reply, and every later page a follow-up
        ///     with the same visibility. For one message with page buttons, use
        ///     <c>PagedReplyExtensions.ReplyPagesAsync</c>.
        /// </summary>
        public async ValueTask ReplyWithFollowUpsAsync(DiscordColor color, IEnumerable<string> pages, string title,
            bool ephemeral)
        {
            foreach (var (index, page) in pages.Index())
                if (index == 0)
                    await ctx.ReplyAsync(color, page, title, ephemeral: ephemeral);
                else
                    await ctx.FollowUpAsync(color, page, title, ephemeral);
        }

        public ValueTask SendErrorResponseAsync(string message)
        {
            LogUserFacingError(ctx.Client.Logger, ctx.Command.FullName, ctx.Guild?.Id, message);
            return ctx.SendPrivateResponseAsync(GrimoireColor.Red, message);
        }

        public ValueTask SendWarningResponseAsync(string message)
        {
            LogUserFacingError(ctx.Client.Logger, ctx.Command.FullName, ctx.Guild?.Id, message);
            return ctx.SendPrivateResponseAsync(GrimoireColor.Yellow, message);
        }

        /// <summary>
        ///     Replies so only the invoker sees it. A deferred slash command response is deleted first and the reply
        ///     sent as an ephemeral follow-up.
        /// </summary>
        private async ValueTask SendPrivateResponseAsync(DiscordColor color, string message)
        {
            if (ctx is not SlashCommandContext
                {
                    Interaction.ResponseState: not DiscordInteractionResponseState.Unacknowledged
                } slashCommandContext)
            {
                await ctx.ReplyAsync(color, message, ephemeral: true);
                return;
            }

            await DiscordRetryPolicy.RetryDiscordRead(async _ => await slashCommandContext.DeleteResponseAsync());
            await ctx.FollowUpAsync(color, message, string.Empty, ephemeral: true);
        }

        /// <summary>
        ///     Replies with every message in <paramref name="error" />: one per failed check when it holds several, as
        ///     applicative validation gives.
        /// </summary>
        public ValueTask SendErrorResponseAsync(Error error)
            => ctx.SendErrorResponseAsync(error.Messages);

        /// <summary>
        ///     Replies to a settings change and runs <paramref name="onSaved" />, usually the mod log entry, only if it
        ///     saved. Setting the value it already has counts as saved: repeating a command replies normally.
        /// </summary>
        public Task ReplyResultAsync<T>(Fin<Write<T>> result, string reply, Func<ValueTask>? onSaved = null,
            DiscordColor? color = null)
        {
            return result.Match(
                _ => Saved(),
                error => ctx.SendErrorResponseAsync(error).AsTask());

            async Task Saved()
            {
                await ctx.ReplyAsync(color, reply);
                if (onSaved is not null)
                    await onSaved();
            }
        }

        [Pure]
        public Validation<Error, Option<DiscordChannel>> GetChannelOption(ChannelOption channelOption,
            DiscordChannel? selectedChannel)
            => channelOption switch
            {
                ChannelOption.Off => Success<Error, Option<DiscordChannel>>(None),
                ChannelOption.CurrentChannel => Success<Error, Option<DiscordChannel>>(ctx.Channel),
                ChannelOption.SelectChannel when selectedChannel is not null
                    => Success<Error, Option<DiscordChannel>>(selectedChannel),
                ChannelOption.SelectChannel => new Invalid("Select a channel when using the Select Channel option."),
                _ => throw new InvariantViolationException("Invalid ChannelOption value.")
            };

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

        [Pure]
        public ModeratorId GetModeratorId() => new(ctx.User.Id);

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

    [LoggerMessage(LogLevel.Information, "Command {Command} rejected in guild {GuildId}: {Reason}")]
    private static partial void LogUserFacingError(ILogger logger, string command, ulong? guildId, string reason);
}
