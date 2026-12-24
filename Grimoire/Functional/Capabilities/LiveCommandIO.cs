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
///     Nothing that creates a message is retried: not the initial response, the defer, a follow-up or a DM. The edit
///     of a response and the delete of a deferred one are retried. Exceptions become error cases through
///     <see cref="DiscordErrors" />.
/// </remarks>
internal sealed class LiveCommandIO(CommandContext ctx) : ICommandIO
{
    private readonly Atom<Option<Delivery>> _deferred = Atom(Option<Delivery>.None);
    private readonly Atom<Option<DiscordChannel>> _directMessages = Atom(
        Option<DiscordChannel>.None
    );
    private readonly Atom<Option<long>> _lastProgress = Atom(Option<long>.None);

    public IO<Option<long>> LastProgress => IO.lift(() => this._lastProgress.Value);

    public IO<Unit> Defer(Delivery delivery) =>
        this.Call("Discord.Defer", "answer this command", async () =>
        {
            this._deferred.Swap(_ => Some(delivery));
            switch (ctx, delivery)
            {
                case (SlashCommandContext slash, _):
                    await slash.DeferResponseAsync(delivery is Delivery.Ephemeral);
                    break;
                case (_, Delivery.DirectMessage):
                    await this.DirectMessageChannelAsync();
                    break;
                default:
                    await ctx.DeferResponseAsync();
                    break;
            }
        });

    /// <summary>
    ///     Runs one reply step through the Discord edge. A text reply the bot can't post in its channel is a refusal
    ///     with the channel, so the boundary tells the guild; an interaction reply needs no channel permission.
    /// </summary>
    private IO<Unit> Call(string name, string action, Func<Task> call) =>
        LiveDiscordIO
            .Attempt(this.Operation(name, action), async _ =>
            {
                await call();
                return unit;
            })
            .Bind(result => result.Match(IO.pure, IO.fail<Unit>));

    private DiscordOperation Operation(string name, string action) =>
        ctx is TextCommandContext
            ? new DiscordOperation(
                name,
                action,
                "this command's response",
                Optional(ctx.Guild).Map(guild => guild.GetGuildId()),
                ctx.GetChannelId(),
                name is "Discord.React" ? "Add Reactions" : "Send Messages"
            )
            : new DiscordOperation(name, action, "this command's response");

    public IO<Unit> Reply(
        Delivery delivery,
        DiscordEmbed embed,
        Seq<DiscordEmbed> followUps,
        Option<ReplyFile> file
    ) =>
        delivery is Delivery.DirectMessage
            ? this.Call("Discord.Reply", "reply to this command", async () =>
            {
                var channel = await this.DirectMessageChannelAsync();
                await channel.SendMessageAsync(Message(embed, file));
                foreach (var page in followUps)
                    await channel.SendMessageAsync(page);
            })
            : this.FirstResponse(
                    "Discord.Reply",
                    () => Message(embed, file),
                    delivery is Delivery.Ephemeral
                )
                .Bind(_ => this.FollowUps(followUps, delivery is Delivery.Ephemeral));

    /// <summary>The embed, with the file as UTF-8 text if there is one.</summary>
    private static DiscordMessageBuilder Message(DiscordEmbed embed, Option<ReplyFile> file) =>
        file.Match(
            attached =>
                new DiscordMessageBuilder()
                    .AddEmbed(embed)
                    .AddFile(
                        attached.Name,
                        new MemoryStream(Encoding.UTF8.GetBytes(attached.Text))
                    ),
            () => new DiscordMessageBuilder().AddEmbed(embed)
        );

    /// <summary>
    ///     The initial response if none was sent yet (not retried), otherwise an edit of it, retried. Which one is
    ///     read when the <c>IO</c> runs. Each attempt builds its own message.
    /// </summary>
    private IO<Unit> FirstResponse(
        string name,
        Func<DiscordMessageBuilder> message,
        bool ephemeral
    ) =>
        IO.lift(() =>
                ctx switch
                {
                    SlashCommandContext
                    {
                        Interaction.ResponseState: DiscordInteractionResponseState.Unacknowledged
                    } slash => this.Call(name, "reply to this command", async () =>
                        await slash.RespondAsync(
                            new DiscordInteractionResponseBuilder(message()).AsEphemeral(ephemeral)
                        )
                    ),
                    TextCommandContext { Response: null } => this.Call(
                        name,
                        "reply to this command",
                        async () => await ctx.RespondAsync(message())
                    ),
                    _ => Retried(
                        this.Call(name, "reply to this command", async () =>
                            await ctx.EditResponseAsync(message())
                        )
                    ),
                }
            )
            .Bind(response => response);

    /// <summary>
    ///     An edit or a delete, repeated on <see cref="DiscordRetry.Reads" /> while Discord fails with a 5xx or no
    ///     answer.
    /// </summary>
    private static IO<Unit> Retried(IO<Unit> call) =>
        call.RetryWhile(DiscordRetry.Reads, DiscordErrors.IsTransient).As();

    /// <summary>Each page as a follow-up, in order. Never retried.</summary>
    private IO<Unit> FollowUps(Seq<DiscordEmbed> pages, bool ephemeral) =>
        pages.IsEmpty
            ? IO.pure(unit)
            : this.Call("Discord.Reply", "reply to this command", async () =>
            {
                foreach (var page in pages)
                    _ = ctx is SlashCommandContext slash
                        ? await slash.FollowupAsync(page, ephemeral)
                        : await ctx.FollowupAsync(page);
            });

    public IO<Unit> ReplyMessage(Delivery delivery, ReplyMessage message) =>
        delivery is Delivery.DirectMessage
            ? this.Call("Discord.Reply", "reply to this command", async () =>
                await (await this.DirectMessageChannelAsync()).SendMessageAsync(message.ToBuilder())
            )
            : this.FirstResponse(
                "Discord.Reply",
                message.ToBuilder,
                delivery is Delivery.Ephemeral
            );

    /// <summary>
    ///     On a slash command already deferred, deletes the deferred response, retried, and sends the refusal as an
    ///     ephemeral follow-up. A deferred response that is already gone counts as deleted.
    /// </summary>
    public IO<Unit> Refuse(Delivery delivery, DiscordEmbed embed) =>
        IO.lift(() =>
                (ctx, delivery) switch
                {
                    (not SlashCommandContext, Delivery.DirectMessage) => this.Call(
                        "Discord.Refuse",
                        "reply to this command",
                        async () =>
                            await (await this.DirectMessageChannelAsync()).SendMessageAsync(embed)
                    ),
                    (
                        SlashCommandContext
                        {
                            Interaction.ResponseState: not DiscordInteractionResponseState.Unacknowledged
                        } slash,
                        _
                    ) => this.RefuseDeferred(slash, embed),
                    _ => this.FirstResponse(
                        "Discord.Refuse",
                        () => new DiscordMessageBuilder().AddEmbed(embed),
                        true
                    ),
                }
            )
            .Bind(refusal => refusal);

    /// <summary>The deferred response deleted, a gone one counting as deleted, then the refusal as an ephemeral follow-up.</summary>
    private IO<Unit> RefuseDeferred(SlashCommandContext slash, DiscordEmbed embed) =>
        Retried(
                this.Call("Discord.DeleteResponse", "replace this command's response", async () =>
                    await slash.DeleteResponseAsync()
                )
            )
            .Catch(error => error is NotFound, _ => IO.pure(unit))
            .As()
            .Bind(_ =>
                this.Call("Discord.Refuse", "reply to this command", async () =>
                    await slash.FollowupAsync(embed, true)
                )
            );

    public IO<Unit> Progress(DiscordEmbed embed, long at) =>
        IO.lift(() => this._lastProgress.Swap(_ => Some(at)))
            .Bind(_ =>
                this._deferred.Value.Filter(delivery => delivery is not Delivery.DirectMessage)
                    .Match(
                        _ =>
                            this.Call(
                                "Discord.Progress",
                                "show this command's progress",
                                async () => await ctx.EditResponseAsync(embed)
                            ),
                        () => IO.pure(unit)
                    )
            );

    private async Task<DiscordChannel> DirectMessageChannelAsync()
    {
        if (this._directMessages.Value.Case is DiscordChannel open)
            return open;

        var member = ctx.Member
            ?? throw new InvariantViolationException(
                $"{ctx.Command.FullName} DMs only inside a guild."
            );
        var channel = await member.CreateDmChannelAsync();
        this._directMessages.Swap(_ => Some<DiscordChannel>(channel));
        return channel;
    }

    public IO<Unit> React(string emoji) =>
        this.Call("Discord.React", "react to your message", async () =>
        {
            if (ctx is TextCommandContext text)
                await text.Message.CreateReactionAsync(DiscordEmoji.FromUnicode(emoji));
        });

    public IO<Unit> Open(Opening opening) =>
        this.Call("Discord.Open", "answer this command", async () =>
        {
            if (ctx is not SlashCommandContext slash)
                throw new InvariantViolationException(
                    $"{ctx.Command.FullName} opens only from a slash command."
                );
            switch (opening)
            {
                case Opening.Modal(var form):
                    await slash.Interaction.CreateResponseAsync(
                        DiscordInteractionResponseType.Modal,
                        form
                    );
                    break;
                case Opening.Message(var content):
                    await slash.RespondAsync(content.AsEphemeral());
                    break;
            }
        });
}
