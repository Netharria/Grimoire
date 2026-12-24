// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The thread lock's reaction shell: it copies the ids and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class ThreadLockEvents(EventRunner runner)
    : IEventHandler<MessageReactionAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageReactionAddedEventArgs args)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (
            args.Guild is not { } server
            || !ThreadReactions.Watched(args.Channel.IsThread, args.User.Id, sender.CurrentUser.Id)
            || args.User is not DiscordMember member
            || args.Emoji.ToReactionEmoji().ToFin() is not Fin<ReactionEmoji>.Succ(var emoji)
        )
            return Task.CompletedTask;

        var guild = server.GetGuildId();
        var thread = args.Channel.GetChannelId();
        var message = args.Message.GetMessageId();
        var poster = new Poster.Member(MemberSnapshot.From(member), member.IsOwner);
        return runner.Run(ThreadLockEnforcement<GrimoireRuntime>.Handler, guild, () =>
            ThreadLockEnforcement<GrimoireRuntime>.Reaction(guild, thread, message, emoji, poster)
        );
    }
}

/// <summary>Which reactions the thread lock looks at. Pure.</summary>
public static class ThreadReactions
{
    /// <summary>A reaction in a thread, by anyone but the bot.</summary>
    [Pure]
    public static bool Watched(bool inThread, ulong user, ulong bot) => inThread && user != bot;
}

public static class ThreadLockEnforcement<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IBotDeletionIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <summary>Removes a message <see cref="Decide" /> judged, announced to the delete log first.</summary>
    public static Eff<RT, Unit> Remove(
        GuildId guild,
        ChannelId thread,
        MessageId message,
        Poster poster
    ) =>
        Removed(
            guild,
            thread,
            poster,
            "message",
            from _ in BotDeletions<RT>.Expect(message, new BotDeletion.ThreadLocked())
            from __ in Discord<RT>.DeleteMessage(thread, message, DeleteReason)
            select unit
        );

    /// <summary>
    ///     Removes the post. When the bot lacks Manage Messages in the thread, the post stays, the guild is told once a
    ///     day, and the step succeeds; any other failure fails it.
    /// </summary>
    private static Eff<RT, Unit> Removed(
        GuildId guild,
        ChannelId thread,
        Poster poster,
        string what,
        Eff<RT, Unit> remove
    ) =>
        Boundary<RT>
            .Attempt(remove)
            .Bind(result =>
                result.Match(
                    _ =>
                        Telemetry<RT>.Count(
                            Counter.ThreadLockEnforced,
                            Tags.Of(
                                (LockTelemetry.ThreadLockWhat, what),
                                (LockTelemetry.ThreadLockAuthor, ThreadLockRules.AuthorTag(poster))
                            )
                        ),
                    error =>
                        error is Forbidden
                            ? Boundary<RT>.Quietly(
                                GuildIssues<RT>.Report(
                                    GuildIssueCatalog.CannotEnforceThreadLock(guild, thread)
                                ),
                                Category,
                                "Could not report guild issue {Code}",
                                "lock.cannot-enforce"
                            )
                            : Eff<RT, Unit>.Fail(error)
                )
            );

    public const string Handler = "ThreadLock";
    public const string DeleteReason = "Thread is locked.";
    private const string Category = "Grimoire.Moderation.Lock";

    public static Eff<RT, Unit> Reaction(
        GuildId guild,
        ChannelId thread,
        MessageId message,
        ReactionEmoji emoji,
        Poster.Member poster
    ) =>
        from enabled in Settings<RT>.IsEnabled(guild, Module.Moderation)
        from _ in Effect.When(enabled, ReactionWhenOn(guild, thread, message, emoji, poster))
        select unit;

    private static Eff<RT, Unit> ReactionWhenOn(
        GuildId guild,
        ChannelId thread,
        MessageId message,
        ReactionEmoji emoji,
        Poster.Member poster
    ) =>
        Decide(guild, thread, poster)
            .Bind(verdict =>
                Effect.When(
                    verdict is ThreadLockVerdict.Remove,
                    Removed(
                        guild,
                        thread,
                        poster,
                        "reaction",
                        from _ in BotDeletions<RT>.ExpectReaction(
                            new ReactionKey(guild, thread, message, poster.Snapshot.User.Id, emoji)
                        )
                        from __ in Discord<RT>.DeleteReaction(
                            guild,
                            thread,
                            message,
                            emoji,
                            poster.Snapshot.User.Id,
                            DeleteReason
                        )
                        select unit
                    )
                )
            );

    /// <summary>Whether a post in the thread goes. Writes nothing: the removal is <see cref="Remove" />.</summary>
    public static Eff<RT, ThreadLockVerdict> Decide(
        GuildId guild,
        ChannelId thread,
        Poster poster
    ) =>
        from now in Clock<RT>.UtcNow
        from locked in ThreadLocks<RT>.Enforces(guild, thread, now)
        from verdict in WhenLocked(guild, thread, poster, locked)
        select verdict;

    private static Eff<RT, ThreadLockVerdict> WhenLocked(
        GuildId guild,
        ChannelId thread,
        Poster poster,
        bool locked
    ) =>
        locked
            ? PermissionsOf(guild, thread, poster)
                .Map(inThread =>
                    ThreadLockRules.Exempt(poster, inThread)
                        ? new ThreadLockVerdict.Exempt().As()
                        : new ThreadLockVerdict.Remove().As()
                )
            : Eff<RT, ThreadLockVerdict>.Pure(new ThreadLockVerdict.NotLocked());

    /// <summary>A member's permissions in the thread; a webhook has none to look up.</summary>
    private static Eff<RT, DiscordPermissions> PermissionsOf(
        GuildId guild,
        ChannelId thread,
        Poster poster
    ) =>
        poster is Poster.Member member
            ? Discord<RT>.PermissionsIn(guild, thread, member.Snapshot.User.Id)
            : Eff<RT, DiscordPermissions>.Pure(DiscordPermissions.None);
}

/// <summary>What the lock decided about a post in a thread.</summary>
public closed record ThreadLockVerdict
{
    /// <summary>Not looked at: not in a thread, or the Moderation module is off.</summary>
    public sealed record NotChecked : ThreadLockVerdict;

    public sealed record NotLocked : ThreadLockVerdict;

    /// <summary>Locked, but its poster keeps posting: Manage Messages in the thread.</summary>
    public sealed record Exempt : ThreadLockVerdict;

    /// <summary>Locked, and the post goes.</summary>
    public sealed record Remove : ThreadLockVerdict;

    /// <summary>This case as a <see cref="ThreadLockVerdict" />.</summary>
    public ThreadLockVerdict As() => this;
}
