// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.Messages;

/// <summary>The one <c>MessageCreated</c> handler: it copies the message and hands the steps to the runner.</summary>
[UsedImplicitly]
internal sealed class MessageEvents(
    EventRunner runner,
    CommandsExtension commands,
    GrimoireMetrics metrics
) : IEventHandler<MessageCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageCreatedEventArgs args) =>
        MessageSkip
            .Of(args, sender.CurrentUser.Id)
            .Match(this.Skipped, () => this.Handle(args, sender.CurrentUser.Id));

    private Task Skipped(SkipReason reason)
    {
        metrics.Count(
            Counter.MessagesSkipped,
            Tags.Of((MessageTelemetry.SkipReasonTag, reason.ToString()))
        );
        return Task.CompletedTask;
    }

    private Task Handle(MessageCreatedEventArgs args, ulong botId) =>
        MessageContext
            .From(args, botId)
            .Match(
                message =>
                    runner.RunSteps(HandleMessage<GrimoireRuntime>.Handler, message.Guild, () =>
                        HandleMessage<GrimoireRuntime>.Run(message, commands.IsBuiltInCommandName)
                    ),
                () => Task.CompletedTask
            );
}

/// <summary>Why a guild message is skipped before any work.</summary>
public enum SkipReason
{
    /// <summary>Another bot's message, outside a thread. Webhooks aren't skipped.</summary>
    Bot,

    /// <summary>A system message (a join, a boost, a pin), outside a thread.</summary>
    System,
}

/// <summary>The gate before <see cref="MessageContext.From" />: messages no step acts on.</summary>
public static class MessageSkip
{
    /// <summary>
    ///     Why the message is skipped; None for a message a step may act on, and for a DM or the bot's own message,
    ///     which <see cref="MessageContext.From" /> drops uncounted.
    /// </summary>
    public static Option<SkipReason> Of(MessageCreatedEventArgs args, ulong botId) =>
        Dropped(args.Guild?.Id, args.Author.Id, botId)
            ? None
            : Of(
                args.Channel.IsThread,
                args.Message.MessageType,
                args.Message.WebhookId is not null,
                args.Author.IsBot
            );

    /// <summary>A DM or the bot's own message, which no step acts on and which isn't counted. Pure.</summary>
    [Pure]
    public static bool Dropped(ulong? guild, ulong author, ulong bot) =>
        guild is null || author == bot;

    /// <summary>
    ///     Only the thread lock acts in threads on any message. Elsewhere every step needs a regular message (a default
    ///     message or a reply) from a member who isn't a bot, or from a webhook. Pure.
    /// </summary>
    public static Option<SkipReason> Of(
        bool inThread,
        DiscordMessageType? type,
        bool webhook,
        bool authorIsBot
    ) =>
        inThread ? None
        : type is not (DiscordMessageType.Default or DiscordMessageType.Reply)
            ? Some(SkipReason.System)
        : !webhook && authorIsBot ? Some(SkipReason.Bot)
        : None;
}

/// <summary>What the steps need of a message, copied once.</summary>
public sealed record MessageContext(
    GuildId Guild,
    string GuildName,
    ChannelId Channel,
    bool InThread,
    IReadOnlyDictionary<ChannelId, ChannelId?> Parents,
    MessageId Message,
    MessageKind Kind,
    Poster Poster,
    MessageFacts Facts,
    MessageCopy Copy
)
{
    /// <summary>
    ///     None for a DM, the bot's own message, and an author that's neither a member nor a webhook: no step acts on
    ///     those.
    /// </summary>
    public static Option<MessageContext> From(MessageCreatedEventArgs args, ulong botId) =>
        args.Guild is not { } guild || MessageSkip.Dropped(guild.Id, args.Author.Id, botId)
            ? None
            : Of(
                new PostedMessage(
                    guild.GetGuildId(),
                    guild.Name,
                    args.Channel.GetChannelId(),
                    args.Channel.IsThread,
                    toSeq(ChannelTree(args.Channel).ToArray()),
                    args.Message.GetMessageId(),
                    args.Message.MessageType,
                    args.Message.Timestamp,
                    args.Message.Content,
                    args.Author.GetUserId(),
                    args.Message.WebhookId is not null,
                    args.Author is DiscordMember member
                        ? new Poster.Member(MemberSnapshot.From(member), member.IsOwner)
                        : None,
                    toSeq(
                        args.Message.Attachments.Select(attachment =>
                                (attachment.Id, attachment.Url)
                            )
                            .ToArray()
                    ),
                    args.Message.Embeds.Count,
                    toSeq(args.Message.MentionedUsers.Select(user => user.GetUserId()).ToArray()),
                    toSeq(args.Message.MentionedRoles.Select(role => role.GetRoleId()).ToArray()),
                    Optional(args.Message.ReferencedMessage).Map(reply => reply.GetMessageId())
                )
            );

    /// <summary>
    ///     What the steps need of a posted message. None for an author that's neither a member nor a webhook: no step
    ///     acts on those.
    /// </summary>
    [Pure]
    public static Option<MessageContext> Of(PostedMessage posted) =>
        PosterOf(posted)
            .Map(poster =>
            {
                var content = posted.Content ?? string.Empty;
                return new MessageContext(
                    posted.Guild,
                    posted.GuildName,
                    posted.Channel,
                    posted.InThread,
                    posted.Channels.ToDictionary(
                        channel => channel.Channel,
                        channel => channel.Parent
                    ),
                    posted.Message,
                    posted.Type is DiscordMessageType.Default or DiscordMessageType.Reply
                        ? MessageKind.Regular
                        : MessageKind.Other,
                    poster,
                    FactsOf(posted, content),
                    CopyOf(posted, content)
                );
            });

    private static Option<Poster> PosterOf(PostedMessage posted) =>
        posted.FromWebhook ? new Poster.Webhook().As() : posted.Member.Map(member => member.As());

    private static MessageFacts FactsOf(PostedMessage posted, string content) =>
        new(
            posted.Message,
            posted.SentAt,
            content.Length,
            content.GetHashCode(StringComparison.Ordinal),
            content.AsSpan().Count('\n'),
            posted.Attachments.Count > 0,
            posted.Embeds,
            posted.MentionedRoles.Count + posted.MentionedUsers.Count
        );

    private static MessageCopy CopyOf(PostedMessage posted, string content) =>
        new(
            posted.Author,
            posted.SentAt,
            content,
            posted.ReplyTo,
            posted
                .Attachments.Filter(attachment => !string.IsNullOrWhiteSpace(attachment.Url))
                .Map(attachment =>
                    (new AttachmentId(attachment.Id), AttachmentUrl.FromDiscord(attachment.Url!))
                )
        )
        {
            Mentions = new MessageMentions(posted.MentionedUsers, posted.MentionedRoles),
        };

    /// <summary>The channel and each parent above it, with its parent's id.</summary>
    private static IEnumerable<(ChannelId Channel, ChannelId? Parent)> ChannelTree(
        DiscordChannel? channel
    )
    {
        while (channel is not null)
        {
            yield return (channel.GetChannelId(), channel.GetParentChannelId());
            channel = channel.Parent;
        }
    }
}

/// <summary>A message as the gateway sent it, read from DSharpPlus into plain values.</summary>
/// <param name="Channels">The channel and each parent above it, with its parent's id.</param>
/// <param name="Member">The author as a member; None for a webhook or a user who isn't one.</param>
/// <param name="Attachments">Each attachment's id and URL, as Discord sent them.</param>
public sealed record PostedMessage(
    GuildId Guild,
    string GuildName,
    ChannelId Channel,
    bool InThread,
    Seq<(ChannelId Channel, ChannelId? Parent)> Channels,
    MessageId Message,
    DiscordMessageType? Type,
    DateTimeOffset SentAt,
    string? Content,
    UserId Author,
    bool FromWebhook,
    Option<Poster.Member> Member,
    Seq<(ulong Id, string? Url)> Attachments,
    int Embeds,
    Seq<UserId> MentionedUsers,
    Seq<RoleId> MentionedRoles,
    Option<MessageId> ReplyTo
);

/// <summary>Who posted a message.</summary>
public closed record Poster
{
    /// <summary>The <c>grimoire.message.poster</c> tag: <c>member</c>, <c>bot</c> or <c>webhook</c>.</summary>
    public abstract string Tag { get; }

    /// <summary>A member, a bot's included.</summary>
    public sealed record Member(MemberSnapshot Snapshot, bool OwnsTheGuild) : Poster
    {
        public override string Tag => this.Snapshot.User.IsBot ? "bot" : "member";
    }

    /// <summary>A webhook, such as a PluralKit proxy.</summary>
    public sealed record Webhook : Poster
    {
        public override string Tag => "webhook";
    }

    /// <summary>This case as a <see cref="Poster" />.</summary>
    public Poster As() => this;
}

/// <summary>A message's kind, as the steps' gates see it.</summary>
public enum MessageKind
{
    /// <summary>A member's own message or reply.</summary>
    Regular,

    /// <summary>A system message ("X pinned a message"), a command's reply, and the like.</summary>
    Other,
}

/// <summary>The message as the log saves it, copied with the rest of the context. The text is checked when saved.</summary>
/// <param name="Author">Who posted it: a webhook's own id for a PluralKit proxy.</param>
public sealed record MessageCopy(
    UserId Author,
    DateTimeOffset CreatedAt,
    string Content,
    Option<MessageId> ReplyTo,
    Seq<(AttachmentId Id, AttachmentUrl Url)> Attachments
)
{
    /// <summary>The users and roles Discord resolved as mentioned in the text.</summary>
    public MessageMentions Mentions { get; init; } = MessageMentions.None;
}

/// <summary>The users and roles a message mentions, as Discord resolved them.</summary>
public sealed record MessageMentions(Seq<UserId> Users, Seq<RoleId> Roles)
{
    public static MessageMentions None { get; } = new([], []);
}

public static class HandleMessage<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, IBotDeletionIO>,
        Has<Eff<RT>, ISpamTrackerIO>,
        Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IXpCooldownIO>,
        Has<Eff<RT>, ICommandCatalogIO>
{
    /// <summary>
    ///     The steps in order: the lock and the spam filter decide, the log saves the message, then the lock or the
    ///     spam filter removes it, or the custom command and XP run. Each step is attempted on its own; the failed ones
    ///     are returned for the boundary to report. <paramref name="isBuiltIn" /> answers whether a name is one of the
    ///     bot's own commands, which a custom command never shadows.
    /// </summary>
    public static Eff<RT, Seq<StepFailure>> Run(
        MessageContext message,
        Func<string, bool> isBuiltIn
    ) =>
        Settings<RT>
            .Read<ModuleStates>(message.Guild)
            .Bind(modules => Steps(message, modules, isBuiltIn));

    private static Eff<RT, Seq<StepFailure>> Steps(
        MessageContext message,
        ModuleStates modules,
        Func<string, bool> isBuiltIn
    ) =>
        from threadLock in Boundary<RT>.Attempt(ThreadLock(message, modules))
        from spam in Boundary<RT>.Attempt(Spam(message, modules, threadLock))
        from logged in Boundary<RT>.Attempt(
            Effect.When(MessageGates.MessageLog(message, modules), SaveMessage<RT>.Run(message))
        )
        from fate in Eff<RT, MessageFate>.Pure(MessageFate.Of(threadLock, spam))
        from acted in Act(message, modules, fate, isBuiltIn)
        from _ in MessageTelemetry<RT>.Handled(fate, message.Poster)
        select Failed(ThreadLockStep, threadLock)
            + Failed(SpamFilterStep, spam)
            + Failed(MessageLogStep, logged)
            + acted;

    private static Eff<RT, ThreadLockVerdict> ThreadLock(
        MessageContext message,
        ModuleStates modules
    ) =>
        MessageGates.ThreadLock(message, modules)
            ? ThreadLockEnforcement<RT>.Decide(message.Guild, message.Channel, message.Poster)
            : Eff<RT, ThreadLockVerdict>.Pure(new ThreadLockVerdict.NotChecked());

    /// <summary>Not scored when the lock removes the message.</summary>
    private static Eff<RT, SpamCheck> Spam(
        MessageContext message,
        ModuleStates modules,
        Fin<ThreadLockVerdict> threadLock
    ) =>
        threadLock is not Fin<ThreadLockVerdict>.Succ(ThreadLockVerdict.Remove)
        && MessageGates.SpamFilter(message, modules)
            ? SpamMessage
                .Of(message)
                .Match(CatchSpam<RT>.Score, () =>
                    Eff<RT, SpamCheck>.Pure(new SpamCheck.NotChecked())
                )
            : Eff<RT, SpamCheck>.Pure(new SpamCheck.NotChecked());

    private static Eff<RT, Seq<StepFailure>> Act(
        MessageContext message,
        ModuleStates modules,
        MessageFate fate,
        Func<string, bool> isBuiltIn
    ) =>
        fate switch
        {
            MessageFate.ThreadLocked => Step(
                ThreadLockStep,
                ThreadLockEnforcement<RT>.Remove(
                    message.Guild,
                    message.Channel,
                    message.Message,
                    message.Poster
                )
            ),
            MessageFate.Spam => Step(
                SpamFilterStep,
                Effect.ForSome(SpamMessage.Of(message), CatchSpam<RT>.Catch)
            ),
            MessageFate.Kept => Kept(message, modules, isBuiltIn),
        };

    private static Eff<RT, Seq<StepFailure>> Step(string name, Eff<RT, Unit> step) =>
        Boundary<RT>.Attempt(step).Map(result => Failed(name, result));

    private static Seq<StepFailure> Failed<A>(string step, Fin<A> result) =>
        result.Match(_ => Seq<StepFailure>(), error => Seq(new StepFailure(step, error)));

    public const string Handler = "MessageCreated";
    public const string ThreadLockStep = "thread_lock";
    public const string SpamFilterStep = "spam_filter";
    public const string MessageLogStep = "message_log";
    public const string CustomCommandsStep = "custom_commands";
    public const string XpStep = "xp";

    /// <summary>The custom command, then XP.</summary>
    private static Eff<RT, Seq<StepFailure>> Kept(
        MessageContext message,
        ModuleStates modules,
        Func<string, bool> isBuiltIn
    ) =>
        from commands in Step(CustomCommandsStep, CustomCommand(message, modules, isBuiltIn))
        from xp in Step(XpStep, Xp(message, modules))
        select commands + xp;

    /// <summary>The custom command a member's message names, when the gate lets it through.</summary>
    private static Eff<RT, Unit> CustomCommand(
        MessageContext message,
        ModuleStates modules,
        Func<string, bool> isBuiltIn
    ) =>
        MessageGates.CustomCommands(message, modules) && message.Poster is Poster.Member member
            ? RunTextCommand<RT>.Run(message, member.Snapshot, isBuiltIn)
            : Effect.Done<RT>();

    /// <summary>XP for a member's message the gate lets through.</summary>
    private static Eff<RT, Unit> Xp(MessageContext message, ModuleStates modules) =>
        MessageGates.Xp(message, modules) && message.Poster is Poster.Member member
            ? EarnXp<RT>.Run(message, member.Snapshot)
            : Effect.Done<RT>();
}

/// <summary>Which messages each step looks at. Pure.</summary>
public static class MessageGates
{
    /// <summary>Every kind of message in a thread, from a member, a bot or a webhook.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static bool ThreadLock(MessageContext message, ModuleStates modules) =>
        modules.Moderation && message.InThread;

    [System.Diagnostics.Contracts.Pure]
    public static bool SpamFilter(MessageContext message, ModuleStates modules) =>
        modules.AntiSpam && FromAPerson(message);

    /// <summary>A regular message or reply from a member who isn't a bot.</summary>
    private static bool FromAPerson(MessageContext message) =>
        message.Kind is MessageKind.Regular
        && message.Poster is Poster.Member { Snapshot.User.IsBot: false };

    /// <summary>
    ///     Regular messages and replies from members who aren't bots, and from webhooks, PluralKit's proxies among them.
    /// </summary>
    [System.Diagnostics.Contracts.Pure]
    public static bool MessageLog(MessageContext message, ModuleStates modules) =>
        modules.MessageLog
        && message.Kind is MessageKind.Regular
        && message.Poster is Poster.Webhook or Poster.Member { Snapshot.User.IsBot: false };

    [System.Diagnostics.Contracts.Pure]
    public static bool CustomCommands(MessageContext message, ModuleStates modules) =>
        modules.Commands && FromAPerson(message);

    [System.Diagnostics.Contracts.Pure]
    public static bool Xp(MessageContext message, ModuleStates modules) =>
        modules.Leveling && FromAPerson(message);
}

/// <summary>What becomes of a message, from the lock's and the spam filter's decisions.</summary>
public closed record MessageFate
{
    /// <summary>The <c>grimoire.message.fate</c> tag.</summary>
    public abstract string Tag { get; }

    /// <summary>The lock first. A decision that failed or wasn't made keeps the message. Pure.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static MessageFate Of(Fin<ThreadLockVerdict> threadLock, Fin<SpamCheck> spam) =>
        threadLock is Fin<ThreadLockVerdict>.Succ(ThreadLockVerdict.Remove) ? new ThreadLocked()
        : spam is Fin<SpamCheck>.Succ(SpamCheck.Scored(SpamVerdict.Spam)) ? new Spam()
        : new Kept();

    public sealed record Kept : MessageFate
    {
        public override string Tag => "kept";
    }

    public sealed record ThreadLocked : MessageFate
    {
        public override string Tag => "thread_locked";
    }

    public sealed record Spam : MessageFate
    {
        public override string Tag => "spam";
    }

    /// <summary>This case as a <see cref="MessageFate" />.</summary>
    public MessageFate As() => this;
}
