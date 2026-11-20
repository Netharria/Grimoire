// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license.See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.Settings.Services;

/// <summary>
///     The settings API for code that hasn't been ported yet (spec 3.1, section 2.5). The document methods are bridges
///     over <see cref="ISettingsIO" />, so they share its cache with ported code, and a write through either is seen
///     by both. Mutes and locks stay on EF until 3.4 and 3.5. Phase 5 deletes the bridge.
/// </summary>
public sealed partial class SettingsModule(
    ISettingsIO settings,
    IDbContextFactory<SettingsDbContext> dbContextFactory,
    IFusionCacheProvider caches,
    ILogger<SettingsModule> logger)
{
    private readonly IFusionCache _cache = caches.GetCache(SettingsCache.Name);

    private readonly IDbContextFactory<SettingsDbContext> _dbContextFactory = dbContextFactory;
    private readonly ILogger<SettingsModule> _logger = logger;

    /// <summary>A guild's document. A missing document is <c>Empty</c>: every setting in it is the default.</summary>
    private Task<Fin<T>> GetDocument<T>(GuildId guildId, CancellationToken cancellationToken)
        where T : class, ISettingsDocument<T>
        => this.Bridge(settings.Read<T>(guildId),
            $"Failed when retrieving the {T.Kind} settings for guild {guildId}", cancellationToken);

    /// <summary>A guild's document with <paramref name="read" /> applied to it (spec 2.5).</summary>
    private async Task<Fin<TOut>> ReadDocument<T, TOut>(GuildId guildId, Func<T, TOut> read,
        CancellationToken cancellationToken)
        where T : class, ISettingsDocument<T>
        => (await this.GetDocument<T>(guildId, cancellationToken)).Map(read);

    /// <summary>
    ///     Applies <paramref name="change" /> to the latest version of a document and stores the result as the next
    ///     version (TD-6). A change that leaves the document as it was stores nothing. See <see cref="ISettingsIO.Update" />.
    /// </summary>
    private Task<Fin<Write<T>>> UpdateDocument<T>(
        GuildId guildId,
        ModeratorId setBy,
        Func<T, Fin<T>> change,
        CancellationToken cancellationToken)
        where T : class, ISettingsDocument<T>
        => this.UpdateDocument<T, T>(guildId, setBy,
            current => change(current).Map(updated => (updated, updated)), cancellationToken);

    /// <summary>
    ///     <see cref="UpdateDocument{T}" />, where the change also says what it changed (spec 2.5). That result is
    ///     worked out against the version the write replaces, so it is right even after a lost race.
    ///     <paramref name="failureMessage" /> is the <see cref="Unavailable" /> message for a defect.
    /// </summary>
    private Task<Fin<Write<TResult>>> UpdateDocument<T, TResult>(
        GuildId guildId,
        ModeratorId setBy,
        Func<T, Fin<(T Document, TResult Result)>> change,
        CancellationToken cancellationToken,
        string failureMessage = "Was not able to save the setting to the database.")
        where T : class, ISettingsDocument<T>
        => this.Bridge(settings.Update(guildId, setBy, DateTimeOffset.UtcNow, change), failureMessage,
            cancellationToken);

    [LoggerMessage(LogLevel.Error, "Settings module operation failed: {message}")]
    private static partial void LogOperationFailure(ILogger logger, string message, Exception? ex);

    /// <summary>
    ///     Runs a settings effect for an unported caller. An expected case passes through. A defect is logged and
    ///     becomes <see cref="Unavailable" />, as before 3.1: the old reply helpers show an error's message, and a
    ///     defect's is an exception's (spec 3.1, section 2.5). Ported code reads through <c>Settings&lt;RT&gt;</c> and
    ///     sees the defect.
    /// </summary>
    private async Task<Fin<T>> Bridge<T>(IO<T> operation, string failureMessage, CancellationToken cancellationToken)
    {
        using var linkedEnvIO = LinkedEnvIO.To(cancellationToken);
        var envIO = linkedEnvIO.Env;
        Error error;
        try
        {
            return await operation.RunAsync(envIO);
        }
        catch (ErrorException ex)
        {
            error = ex.ToError();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Errors.Cancelled;
        }
        catch (Exception ex)
        {
            error = Error.New(ex);
        }

        if (!error.IsExceptional)
            return error;
        var exception = error.ToException();
        LogOperationFailure(this._logger, exception.Message, exception);
        return Unavailable.From(failureMessage, exception);
    }

    /// <summary>
    ///     The IO edge for the EF code that remains (mutes and locks, until 3.4 and 3.5): a thrown exception becomes
    ///     <see cref="Unavailable" />, with the exception kept for the log (Q1).
    /// </summary>
    private async Task<Fin<T>> ExecuteSafelyAsync<T>(
        Func<CancellationToken, Task<Fin<T>>> operation,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation(cancellationToken);
        }
        catch (Exception ex)
        {
            LogOperationFailure(this._logger, ex.Message, ex);
            return Unavailable.From(failureMessage, ex);
        }
    }

    public Task<Fin<Option<ChannelId>>> GetUserCommandChannel(GuildId guildId,
        CancellationToken cancellationToken = default)
        => GetDocument<GeneralConfig>(guildId, cancellationToken)
            .MapFin(general => Optional(general.UserCommandChannel));

    public Task<Fin<Write<Option<ChannelId>>>> SetUserCommandChannelSetting(
        GuildId guildId,
        ModeratorId moderatorId,
        ChannelId? channelId,
        CancellationToken cancellationToken = default)
        => UpdateDocument<GeneralConfig>(guildId, moderatorId,
                general => general with { UserCommandChannel = channelId }, cancellationToken)
            .MapFin(write => write.Map(general => Optional(general.UserCommandChannel)));
}
