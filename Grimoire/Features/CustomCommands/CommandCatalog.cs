// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Settings;
using LanguageExt;
using LanguageExt.Traits;
using ZiggyCreatures.Caching.Fusion;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands;

public static class CommandCatalog<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>
{
    public static Eff<RT, Option<LearnedCommand>> Find(GuildId guild, CustomCommandName name) =>
        Of(guild).Map(catalog => catalog.Find(name));

    public static Eff<RT, Catalog> Of(GuildId guild) =>
        Trait.Bind(catalog => catalog.Get(guild).As());

    private static Eff<RT, ICommandCatalogIO> Trait => Has<Eff<RT>, RT, ICommandCatalogIO>.ask.As();

    /// <summary>After a write: the next read loads the server's commands again.</summary>
    public static Eff<RT, Unit> Forget(GuildId guild) =>
        Trait.Bind(catalog => catalog.Forget(guild).As());
}

/// <summary>Each server's current commands, cached; the only way custom commands are read for use.</summary>
public interface ICommandCatalogIO
{
    /// <summary>The server's commands, from the cache or one query.</summary>
    IO<Catalog> Get(GuildId guild);

    /// <summary>Drops the server's entry after a write: the next read loads the commands again.</summary>
    IO<Unit> Forget(GuildId guild);
}

/// <summary>A server's current commands, by name, as one load read them.</summary>
/// <param name="Generation">How many writes the server had had in this process when the load began.</param>
public sealed record Catalog(HashMap<CustomCommandName, LearnedCommand> Commands, long Generation)
{
    public static Catalog Empty { get; } = new(HashMap<CustomCommandName, LearnedCommand>(), 0);

    [Pure]
    public Option<LearnedCommand> Find(CustomCommandName name) => this.Commands.Find(name);

    /// <summary>The newest version per name: of two versions of one name, the later. Pure.</summary>
    [Pure]
    public static Catalog Of(Seq<LearnedCommand> commands, long generation) =>
        new(
            commands.Fold(HashMap<CustomCommandName, LearnedCommand>(), (map, command) =>
                map.Find(command.Name).Exists(known => known.CreatedAt >= command.CreatedAt)
                    ? map
                    : map.AddOrUpdate(command.Name, command)
            ),
            generation
        );
}

internal sealed class LiveCommandCatalogIO(
    IDatabaseIO database,
    ITelemetryIO telemetry,
    IFusionCacheProvider caches
) : ICommandCatalogIO
{
    /// <summary>How many times a read reloads a catalog loaded before the newest write.</summary>
    internal const int ReadAttempts = 3;

    private readonly IFusionCache _cache = caches.GetCache(CommandCatalogCache.Name);

    /// <summary>Each server's writes in this process, counted.</summary>
    private readonly ConcurrentDictionary<GuildId, long> _generations = new();

    /// <summary>
    ///     A catalog loaded before this process's newest write for the server is expired and loaded again, at most
    ///     <see cref="ReadAttempts" /> times in all. A failed load fails with its own error: an outage is
    ///     <c>Unavailable</c>.
    /// </summary>
    public IO<Catalog> Get(GuildId guild) =>
        IO.liftAsync(env => this.Read(guild, env.Token))
            .Bind(read => read.Match(IO.pure, IO.fail<Catalog>));

    public IO<Unit> Forget(GuildId guild) =>
        IO.liftAsync(async env =>
        {
            this._generations.AddOrUpdate(guild, 1, (_, known) => known + 1);
            await this._cache.RemoveAsync(CommandCatalogCache.Key(guild), token: env.Token);
            return unit;
        });

    private async Task<Fin<Catalog>> Read(GuildId guild, CancellationToken token)
    {
        var key = CommandCatalogCache.Key(guild);
        try
        {
            var catalog = await this.Load(guild, key, token);
            for (
                var attempt = 1;
                attempt < ReadAttempts && catalog.Generation < this.Generation(guild);
                attempt++
            )
            {
                await this._cache.ExpireAsync(key, token: token);
                catalog = await this.Load(guild, key, token);
            }

            return catalog;
        }
        catch (Exception ex)
        {
            return LiveSettingsIO.ToError(ex, token);
        }
    }

    /// <summary>
    ///     Reads through the cache. A failed load with a stale catalog cached is answered with that catalog by
    ///     fail-safe; with none, the load's error is thrown as it is.
    /// </summary>
    private async Task<Catalog> Load(GuildId guild, string key, CancellationToken token) =>
        await this._cache.GetOrSetAsync<Catalog>(
            key,
            async (_, factoryToken) =>
            {
                var generation = this.Generation(guild);
                using var linkedEnvIO = LinkedEnvIO.To(factoryToken);
                var sql = CustomCommandSql.Current(guild);
                var rows = await DbCalls
                    .Run(database, telemetry, sql, db => db.Query<CustomCommandSql.CommandRow>(sql))
                    .RunAsync(linkedEnvIO.Env);
                return Catalog.Of(rows.Map(row => row.ToCommand()), generation);
            },
            token: token
        );

    private long Generation(GuildId guild) => this._generations.GetValueOrDefault(guild);
}

public static class CommandCatalogCache
{
    public const string Name = "CustomCommands";

    /// <summary>How long a server's commands stay cached without a write.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromHours(1);

    /// <summary>The longest an outage is covered with the last good catalog.</summary>
    public static readonly TimeSpan FailSafeMaxDuration = TimeSpan.FromDays(1);

    public static string Key(GuildId guild) => $"CustomCommands_{guild}";
}
