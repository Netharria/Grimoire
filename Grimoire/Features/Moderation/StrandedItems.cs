// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The stranded items' worker. Every 5 minutes, once the guild download has finished, it finds the servers the bot
///     isn't in that hold a mute or lock in force past its end, and expires each server's as its own item.
/// </summary>
internal sealed class StrandedItemsService(GrimoireEnv env)
    : EffectBackgroundService(env, TimeSpan.FromMinutes(5))
{
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from downloaded in Discord<GrimoireRuntime>.GuildsDownloaded
        from joined in Discord<GrimoireRuntime>.JoinedGuilds
        from _ in Effect.When(downloaded && !joined.IsEmpty, ExpireStranded(joined))
        select unit;

    private Eff<GrimoireRuntime, Unit> ExpireStranded(Seq<GuildId> joined) =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from guilds in StrandedItems<GrimoireRuntime>.Guilds(joined, now)
        from _ in guilds.Fold(Effect.Done<GrimoireRuntime>(), (done, guild) =>
            done.Bind(_ =>
                Items.Item(
                    $"stranded {guild.Value}",
                    StrandedItems<GrimoireRuntime>.Expire(guild, now)
                )
            )
        )
        select unit;
}

/// <summary>
///     Mutes and locks in servers the bot was removed from. Each ends at its end time as if it expired, with nothing
///     done on Discord: a mute or channel lock with <see cref="ItemFailure.BotRemoved" />, which <c>/Unmute</c> and
///     <c>/Unlock</c> undo if the bot is invited back.
/// </summary>
public static class StrandedItems<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>The servers not in <paramref name="joined" /> with a mute or lock in force past its end.</summary>
    public static Eff<RT, Seq<GuildId>> Guilds(Seq<GuildId> joined, DateTimeOffset now) =>
        from mutes in Db<RT>.Query<StrandedGuildRecord>(MuteSql.StrandedGuilds(joined, now))
        from locks in Db<RT>.Query<StrandedGuildRecord>(LockSql.StrandedGuilds(joined, now))
        select (mutes + locks).Map(row => row.Guild).Distinct();

    /// <summary>
    ///     Asks Discord for the server first: found, the bot is back and nothing changes; any failure but
    ///     <c>NotFound</c> fails the item and nothing changes. Then every item in force past its end expires at its end,
    ///     in one transaction, each logged and counted.
    /// </summary>
    public static Eff<RT, Unit> Expire(GuildId guild, DateTimeOffset now) =>
        from found in Effect.OrNone(Discord<RT>.GetGuild(guild))
        from _ in Effect.When(found.IsNone, Expired(guild, now))
        select unit;

    private static Eff<RT, Unit> Expired(GuildId guild, DateTimeOffset now) =>
        from expired in Db<RT>.Transaction(session =>
            from mutes in session.Query<MuteSql.StrandedMuteRecord>(
                MuteSql.ExpireStranded(guild, now)
            )
            from channels in session.Query<LockSql.StrandedLockRecord>(
                LockSql.ExpireStrandedChannels(guild, now)
            )
            from threads in session.Query<LockSql.StrandedLockRecord>(
                LockSql.ExpireStrandedThreads(guild, now)
            )
            select (Mutes: mutes, Channels: channels, Threads: threads)
        )
        from _ in Telemetry<RT>.Tag(
            Tags.Of(
                (
                    ModerationTelemetry.StrandedExpired,
                    expired.Mutes.Count + expired.Channels.Count + expired.Threads.Count
                )
            )
        )
        from __ in expired.Mutes.Traverse(mute => Mute(guild, mute)).As()
        from ___ in expired
            .Channels.Traverse(channel => Lock(guild, channel, LockTelemetry.Channel))
            .As()
        from ____ in expired
            .Threads.Traverse(thread => Lock(guild, thread, LockTelemetry.Thread))
            .As()
        select unit;

    private static Eff<RT, Unit> Mute(GuildId guild, MuteSql.StrandedMuteRecord mute) =>
        from _ in Log<RT>.Information(
            Category,
            "Expired mute {SinId} in guild {GuildId}, which the bot is no longer in, at its end {EndTime}",
            mute.SinId,
            guild.Value,
            mute.EndTime
        )
        from __ in MuteTelemetry<RT>.Transition("expired", MuteTelemetry.ViaLeftServer)
        select unit;

    private const string Category = "Grimoire.Moderation.Outbox";

    private static Eff<RT, Unit> Lock(
        GuildId guild,
        LockSql.StrandedLockRecord locked,
        string kind
    ) =>
        from _ in Log<RT>.Information(
            Category,
            "Expired {Kind} lock on {ChannelId} in guild {GuildId}, which the bot is no longer in, at its end {EndTime}",
            kind,
            locked.Channel.Value,
            guild.Value,
            locked.EndTime
        )
        from __ in LockTelemetry<RT>.Transition("expired", LockTelemetry.ViaLeftServer, kind)
        select unit;
}

/// <summary>A server, as the stranded queries read it.</summary>
public sealed record StrandedGuildRecord(long GuildId)
{
    public GuildId Guild => new(unchecked((ulong)GuildId));
}
