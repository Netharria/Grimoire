// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The thread lock's event shells: they copy the ids and hand the effect to the runner.</summary>
[JetBrains.Annotations.UsedImplicitly]
internal sealed class ThreadLockEvents(EventRunner runner)
    : IEventHandler<MessageCreatedEventArgs>, IEventHandler<MessageReactionAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageCreatedEventArgs args)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (args.Guild is null || !args.Channel.IsThread || args.Author.Id == sender.CurrentUser.Id)
            return Task.CompletedTask;

        ThreadPoster? poster = args.Message.WebhookId is not null
            ? new ThreadPoster.Webhook()
            : args.Author is DiscordMember member
                ? new ThreadPoster.Member(member.GetUserId(), member.IsBot)
                : null;
        if (poster is null)
            return Task.CompletedTask;

        var guild = args.Guild.GetGuildId();
        var thread = args.Channel.GetChannelId();
        var message = args.Message.GetMessageId();
        return runner.Run(ThreadLockEnforcement<GrimoireRuntime>.Handler, guild,
            () => ThreadLockEnforcement<GrimoireRuntime>.Message(guild, thread, message, poster));
    }

    public Task HandleEventAsync(DiscordClient sender, MessageReactionAddedEventArgs args)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (args.Guild is null || !args.Channel.IsThread || args.User.Id == sender.CurrentUser.Id
            || args.User is not DiscordMember member
            || args.Emoji.ToReactionEmoji().ToFin() is not Fin<ReactionEmoji>.Succ(var emoji))
            return Task.CompletedTask;

        var guild = args.Guild.GetGuildId();
        var thread = args.Channel.GetChannelId();
        var message = args.Message.GetMessageId();
        var user = member.GetUserId();
        return runner.Run(ThreadLockEnforcement<GrimoireRuntime>.Handler, guild,
            () => ThreadLockEnforcement<GrimoireRuntime>.Reaction(guild, thread, message, emoji, user, member.IsBot));
    }
}

/// <summary>Who posted or reacted in a thread, as the lock needs to know.</summary>
public abstract record ThreadPoster
{
    private ThreadPoster()
    {
    }

    /// <summary>A member, a bot's included: exempt only with Manage Messages there.</summary>
    public sealed record Member(UserId User, bool IsBot) : ThreadPoster;

    /// <summary>A webhook, such as a PluralKit proxy: never exempt.</summary>
    public sealed record Webhook : ThreadPoster;
}

/// <summary>Who a thread lock spares. Pure.</summary>
public static class ThreadLockRules
{
    /// <summary>Staff keep posting: Manage Messages (or Administrator) in the thread. A webhook is never spared.</summary>
    [Pure]
    public static bool Exempt(ThreadPoster poster, DiscordPermissions inThread) =>
        poster is ThreadPoster.Member
        && (inThread.HasPermission(DiscordPermission.ManageMessages)
            || inThread.HasPermission(DiscordPermission.Administrator));

    /// <summary>The <c>grimoire.thread_lock.author</c> tag.</summary>
    [Pure]
    public static string AuthorTag(ThreadPoster poster) => poster switch
    {
        ThreadPoster.Webhook => "webhook",
        ThreadPoster.Member { IsBot: true } => "bot",
        _ => "member"
    };
}

/// <summary>
///     A message or reaction in a locked thread is removed. The cheap checks first: the cached module flag, then the
///     in-memory index; only a post in a locked thread costs a permission lookup. A message's delete is announced to
///     the delete log first.
/// </summary>
public static class ThreadLockEnforcement<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IThreadLockIO>, Has<Eff<RT>, IBotDeletionIO>,
    Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "ThreadLock";
    public const string DeleteReason = "Thread is locked.";
    private const string Category = "Grimoire.Moderation.Lock";

    public static Eff<RT, Unit> Message(GuildId guild, ChannelId thread, MessageId message, ThreadPoster poster) =>
        Enforce(guild, thread, poster, "message",
            from _ in BotDeletions<RT>.Expect(message, BotDeletionReason.ThreadLocked)
            from __ in Discord<RT>.DeleteMessage(thread, message, DeleteReason)
            select unit);

    public static Eff<RT, Unit> Reaction(GuildId guild, ChannelId thread, MessageId message, ReactionEmoji emoji,
        UserId user, bool isBot) =>
        Enforce(guild, thread, new ThreadPoster.Member(user, isBot), "reaction",
            Discord<RT>.DeleteReaction(guild, thread, message, emoji, user, DeleteReason));

    private static Eff<RT, Unit> Enforce(GuildId guild, ChannelId thread, ThreadPoster poster, string what,
        Eff<RT, Unit> remove) =>
        from enabled in Settings<RT>.IsEnabled(guild, Module.Moderation)
        from _ in Effect.When(enabled, WhenLocked(guild, thread, poster, what, remove))
        select unit;

    private static Eff<RT, Unit> WhenLocked(GuildId guild, ChannelId thread, ThreadPoster poster, string what,
        Eff<RT, Unit> remove) =>
        from now in Clock<RT>.UtcNow
        from locked in ThreadLocks<RT>.Enforces(guild, thread, now)
        from _ in Effect.When(locked, UnlessExempt(guild, thread, poster, what, remove))
        select unit;

    private static Eff<RT, Unit> UnlessExempt(GuildId guild, ChannelId thread, ThreadPoster poster, string what,
        Eff<RT, Unit> remove) =>
        from inThread in PermissionsOf(guild, thread, poster)
        from _ in Effect.Unless(ThreadLockRules.Exempt(poster, inThread), Remove(guild, thread, poster, what, remove))
        select unit;

    /// <summary>A member's permissions in the thread; a webhook has none to look up.</summary>
    private static Eff<RT, DiscordPermissions> PermissionsOf(GuildId guild, ChannelId thread, ThreadPoster poster) =>
        poster is ThreadPoster.Member(var user, _)
            ? Discord<RT>.PermissionsIn(guild, thread, user)
            : Eff<RT, DiscordPermissions>.Pure(DiscordPermissions.None);

    /// <summary>
    ///     Removes the post. When the bot lacks Manage Messages in the thread, the post stays, the guild is told once a
    ///     day, and the handler succeeds; any other failure fails it.
    /// </summary>
    private static Eff<RT, Unit> Remove(GuildId guild, ChannelId thread, ThreadPoster poster, string what,
        Eff<RT, Unit> remove) =>
        Boundary<RT>.Attempt(remove).Bind(result => result.Match(
            Succ: _ => Telemetry<RT>.Count(Counter.ThreadLockEnforced,
                Tags.Of((TelemetryNames.ThreadLockWhat, what),
                    (TelemetryNames.ThreadLockAuthor, ThreadLockRules.AuthorTag(poster)))),
            Fail: error => error is Forbidden
                ? Boundary<RT>.Quietly(GuildIssues<RT>.Report(GuildIssueCatalog.CannotEnforceThreadLock(guild, thread)),
                    Category, "Could not report guild issue {Code}", "lock.cannot-enforce")
                : Eff<RT, Unit>.Fail(error)));
}
