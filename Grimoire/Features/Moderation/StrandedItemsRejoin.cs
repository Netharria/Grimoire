// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>The shell: a server the bot joins, handed to the runner.</summary>
[UsedImplicitly]
internal sealed class StrandedItemsRejoinHandler(EventRunner runner)
    : IEventHandler<GuildCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildCreatedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        return runner.Run(StrandedItemsRejoin<GrimoireRuntime>.Handler, guild, () =>
            StrandedItemsRejoin<GrimoireRuntime>.Run(guild)
        );
    }
}

/// <summary>
///     The bot joins a server: if mutes or channel locks there ended while it was away in the past 30 days, the
///     moderators get one setup problem listing them, to undo with <c>/Unmute</c> and <c>/Unlock</c>.
/// </summary>
public static class StrandedItemsRejoin<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "StrandedItemsRejoin";

    /// <summary>How far back the notice looks.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    public static Eff<RT, Unit> Run(GuildId guild) =>
        from now in Clock<RT>.UtcNow
        from mutes in Db<RT>.Query<MuteSql.StrandedMuteRecord>(
            MuteSql.BotRemovedSince(guild, now - Window)
        )
        from locks in Db<RT>.Query<LockSql.StrandedLockRecord>(
            LockSql.ChannelsBotRemovedSince(guild, now - Window)
        )
        from _ in Effect.Unless(
            mutes.IsEmpty && locks.IsEmpty,
            GuildIssues<RT>.Report(
                GuildIssueCatalog.ItemsEndedWhileAway(
                    guild,
                    mutes.Map(mute => mute.UserId).Distinct(),
                    locks.Map(locked => locked.ChannelId).Distinct()
                )
            )
        )
        select unit;
}
