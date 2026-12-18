// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Capabilities;

/// <summary>
///     The reply capability for one invocation. It holds the invoker's DM channel once opened, the delivery once
///     deferred and the time of the last progress, each in an <c>Atom</c>.
/// </summary>
/// <remarks>
///     Nothing that creates a message is retried: not the initial response, the defer, a follow-up or a DM. Edits and
///     deletes keep <see cref="DiscordRetryPolicy" />. Exceptions become error cases through
///     <see cref="DiscordErrors" />.
/// </remarks>
internal sealed class LiveCommandIO(CommandContext ctx) : ICommandIO
{
    private readonly Atom<Option<Delivery>> _deferred = Atom(Option<Delivery>.None);
    private readonly Atom<Option<DiscordChannel>> _directMessages = Atom(Option<DiscordChannel>.None);
    private readonly Atom<Option<long>> _lastProgress = Atom(Option<long>.None);

    public IO<Option<long>> LastProgress => IO.lift(() => this._lastProgress.Value);

    public IO<Unit> Defer(Delivery delivery) =>
        Call("Discord.Defer", "answer this command", async () =>
        {
            this._deferred.Swap(_ => Some(delivery));
            switch (ctx, delivery)
            {
                case (SlashCommandContext slash, _):
                    await slash.DeferResponseAsync(delivery is Delivery.Ephemeral);
                    break;
                case (_, Delivery.DirectMessage):
                    await DirectMessageChannelAsync();
                    break;
                default:
                    await ctx.DeferResponseAsync();
                    break;
            }
        });

    public IO<Unit> Reply(Delivery delivery, DiscordEmbed embed, Seq<DiscordEmbed> followUps,
        Option<ReplyFile> file) =>
        Call("Discord.Reply", "reply to this command", async () =>
        {
            if (delivery is Delivery.DirectMessage)
            {
                var channel = await DirectMessageChannelAsync();
                await channel.SendMessageAsync(Message(embed, file));
                foreach (var page in followUps)
                    await channel.SendMessageAsync(page);
                return;
            }

            await FirstResponseAsync(embed, file, delivery is Delivery.Ephemeral);
            foreach (var page in followUps)
                _ = ctx is SlashCommandContext slash
                    ? await slash.FollowupAsync(page, delivery is Delivery.Ephemeral)
                    : await ctx.FollowupAsync(page);
        });

    public IO<Unit> ReplyMessage(Delivery delivery, ReplyMessage message) =>
        Call("Discord.Reply", "reply to this command", async () =>
        {
            if (delivery is Delivery.DirectMessage)
                await (await DirectMessageChannelAsync()).SendMessageAsync(message.ToBuilder());
            else
                await FirstResponseAsync(message.ToBuilder(), delivery is Delivery.Ephemeral);
        });

    /// <summary>
    ///     On a slash command already deferred, deletes the deferred response and sends the refusal as an ephemeral
    ///     follow-up.
    /// </summary>
    public IO<Unit> Refuse(Delivery delivery, DiscordEmbed embed) =>
        Call("Discord.Refuse", "reply to this command", async () =>
        {
            switch (ctx, delivery)
            {
                case (not SlashCommandContext, Delivery.DirectMessage):
                    await (await DirectMessageChannelAsync()).SendMessageAsync(embed);
                    break;
                case (SlashCommandContext
                {
                    Interaction.ResponseState: not DiscordInteractionResponseState.Unacknowledged
                } slash, _):
                    await DiscordRetryPolicy.RetryDiscordRead(async _ => await slash.DeleteResponseAsync());
                    await slash.FollowupAsync(embed, true);
                    break;
                default:
                    await FirstResponseAsync(embed, None, true);
                    break;
            }
        });

    public IO<Unit> Progress(DiscordEmbed embed, long at) =>
        IO.lift(() => this._lastProgress.Swap(_ => Some(at)))
            .Bind(_ => this._deferred.Value.Filter(delivery => delivery is not Delivery.DirectMessage).Match(
                _ => Call("Discord.Progress", "show this command's progress", async () =>
                    await ctx.EditResponseAsync(embed)),
                () => IO.pure(unit)));

    public IO<Unit> React(string emoji) =>
        Call("Discord.React", "react to your message", async () =>
        {
            if (ctx is TextCommandContext text)
                await text.Message.CreateReactionAsync(DiscordEmoji.FromUnicode(emoji));
        });

    public IO<Unit> Open(Opening opening) =>
        Call("Discord.Open", "answer this command", async () =>
        {
            if (ctx is not SlashCommandContext slash)
                throw new InvariantViolationException($"{ctx.Command.FullName} opens only from a slash command.");
            switch (opening)
            {
                case Opening.Modal(var form):
                    await slash.Interaction.CreateResponseAsync(DiscordInteractionResponseType.Modal, form);
                    break;
                case Opening.Message(var content):
                    await slash.RespondAsync(content.AsEphemeral());
                    break;
            }
        });

    /// <summary>
    ///     The initial response if none was sent yet (not retried), otherwise an edit of it. Each attempt builds its own
    ///     message.
    /// </summary>
    private Task FirstResponseAsync(DiscordEmbed embed, Option<ReplyFile> file, bool ephemeral) =>
        FirstResponseAsync(Message(embed, file), ephemeral);

    private async Task FirstResponseAsync(DiscordMessageBuilder message, bool ephemeral)
    {
        switch (ctx)
        {
            case SlashCommandContext
            {
                Interaction.ResponseState: DiscordInteractionResponseState.Unacknowledged
            } slash:
                await slash.RespondAsync(
                    new DiscordInteractionResponseBuilder(message).AsEphemeral(ephemeral));
                break;
            case TextCommandContext { Response: null }:
                await ctx.RespondAsync(message);
                break;
            default:
                await DiscordRetryPolicy.RetryDiscordRead(async _ =>
                {
                    await ctx.EditResponseAsync(message);
                });
                break;
        }
    }

    /// <summary>The embed, with the file as UTF-8 text if there is one.</summary>
    private static DiscordMessageBuilder Message(DiscordEmbed embed, Option<ReplyFile> file) =>
        file.Match(
            attached => new DiscordMessageBuilder().AddEmbed(embed)
                .AddFile(attached.Name, new MemoryStream(Encoding.UTF8.GetBytes(attached.Text))),
            () => new DiscordMessageBuilder().AddEmbed(embed));

    private async Task<DiscordChannel> DirectMessageChannelAsync()
    {
        if (this._directMessages.Value.Case is DiscordChannel open)
            return open;

        var member = ctx.Member
                     ?? throw new InvariantViolationException($"{ctx.Command.FullName} DMs only inside a guild.");
        var channel = await member.CreateDmChannelAsync();
        this._directMessages.Swap(_ => Some<DiscordChannel>(channel));
        return channel;
    }

    /// <summary>
    ///     Runs one reply step through the Discord edge. A text reply the bot can't post in its channel is a refusal
    ///     with the channel, so the boundary tells the guild; an interaction reply needs no channel permission.
    /// </summary>
    private IO<Unit> Call(string name, string action, Func<Task> call) =>
        LiveDiscordIO.Attempt(Operation(name, action), async _ =>
            {
                await call();
                return unit;
            })
            .Bind(result => result.Match(IO.pure, IO.fail<Unit>));

    private DiscordOperation Operation(string name, string action) =>
        ctx is TextCommandContext
            ? new DiscordOperation(name, action, "this command's response",
                Optional(ctx.Guild).Map(guild => guild.GetGuildId()), ctx.GetChannelId(),
                name is "Discord.React" ? "Add Reactions" : "Send Messages")
            : new DiscordOperation(name, action, "this command's response");
}
