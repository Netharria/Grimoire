// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>
///     Keeps each guild's invites tracked: listed when the guild becomes available or the bot joins it, changed by
///     invite creates and deletes, forgotten when the bot leaves.
/// </summary>
[UsedImplicitly]
internal sealed class InviteEvents(EventRunner runner)
    : IEventHandler<GuildAvailableEventArgs>,
        IEventHandler<GuildCreatedEventArgs>,
        IEventHandler<GuildDeletedEventArgs>,
        IEventHandler<InviteCreatedEventArgs>,
        IEventHandler<InviteDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildAvailableEventArgs args) =>
        this.Sync(args.Guild.GetGuildId());

    private Task Sync(GuildId guild) =>
        runner.Run(TrackInvites<GrimoireRuntime>.SyncHandler, guild, () =>
            TrackInvites<GrimoireRuntime>.Guild(guild)
        );

    public Task HandleEventAsync(DiscordClient sender, GuildDeletedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        return runner.Run(TrackInvites<GrimoireRuntime>.ForgetHandler, guild, () =>
            InviteTracker<GrimoireRuntime>.Forget(guild)
        );
    }

    public Task HandleEventAsync(DiscordClient sender, InviteCreatedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var invite = InviteSnapshot.From(args.Invite);
        return runner.Run(TrackInvites<GrimoireRuntime>.CreatedHandler, guild, () =>
            InviteTracker<GrimoireRuntime>.Created(guild, invite)
        );
    }

    public Task HandleEventAsync(DiscordClient sender, InviteDeletedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var code = InviteCode.FromDiscord(args.Invite.Code);
        return runner.Run(TrackInvites<GrimoireRuntime>.DeletedHandler, guild, () =>
            TrackInvites<GrimoireRuntime>.Deleted(guild, code)
        );
    }

    public Task HandleEventAsync(DiscordClient sender, GuildCreatedEventArgs args) =>
        this.Sync(args.Guild.GetGuildId());
}

public static class TrackInvites<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IInviteTrackerIO>
{
    public const string SyncHandler = "InviteSync";
    public const string ForgetHandler = "InviteForget";
    public const string CreatedHandler = "InviteCreated";
    public const string DeletedHandler = "InviteDeleted";

    /// <summary>
    ///     Lists the guild's invites and tracks them. A refused listing untracks the guild; a guild the bot left is
    ///     skipped; any other failure fails, leaving the guild as it was.
    /// </summary>
    public static Eff<RT, Unit> Guild(GuildId guild) =>
        from read in Boundary<RT>.Attempt(Discord<RT>.GetInvites(guild))
        from outcome in Synced(guild, read)
        from _ in UserLogTelemetry<RT>.InviteSync(outcome)
        select unit;

    private static Eff<RT, InviteSyncOutcome> Synced(GuildId guild, Fin<InviteListing> read) =>
        read.Match(
            listing =>
                Clock<RT>
                    .UtcNow.Bind(at => InviteTracker<RT>.Track(guild, listing, at))
                    .Map(_ => InviteSyncOutcome.Tracked),
            error =>
                error switch
                {
                    Forbidden => InviteTracker<RT>
                        .Forget(guild)
                        .Map(_ => InviteSyncOutcome.CannotSee),
                    NotFound => Eff<RT, InviteSyncOutcome>.Pure(InviteSyncOutcome.Gone),
                    _ => Eff<RT, InviteSyncOutcome>.Fail(error),
                }
        );

    /// <summary>Marks the invite gone; never reads the audit log.</summary>
    public static Eff<RT, Unit> Deleted(GuildId guild, InviteCode code) =>
        from at in Clock<RT>.UtcNow
        from marked in InviteTracker<RT>.Deleted(guild, code, at)
        from _ in UserLogTelemetry<RT>.InviteDeleted(marked)
        select unit;
}

/// <summary>How a guild's invite listing went.</summary>
public enum InviteSyncOutcome
{
    Tracked,

    /// <summary>The bot lacks Manage Server: the guild is untracked.</summary>
    CannotSee,

    /// <summary>The bot is no longer in the guild.</summary>
    Gone,
}
