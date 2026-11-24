// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.LogCleanup;

internal sealed class CleanupLogsBackgroundTask(
    IServiceProvider serviceProvider,
    IDbContextFactory<GrimoireDbContext> dbContextFactory,
    ILogger<CleanupLogsBackgroundTask> logger,
    TimeProvider timeProvider)
    : GenericBackgroundService(serviceProvider, logger, TimeSpan.FromMinutes(1))
{
    /// <summary>
    ///     The history trim scans every member's avatars, nicknames and usernames, and little changes between ticks,
    ///     so it runs once a day rather than every minute.
    /// </summary>
    private static readonly TimeSpan _historyTrimInterval = TimeSpan.FromDays(1);

    private DateTimeOffset? _lastHistoryTrim;

    protected override async Task RunTask(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var discordClient = serviceProvider.GetRequiredService<DiscordClient>();
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var oldDate = DateTime.UtcNow - TimeSpan.FromDays(30);
        var oldLogMessages = await dbContext.OldLogMessages
            .AsNoTracking()
            .Where(oldLogMessage => oldLogMessage.CreatedAt < oldDate)
            .GroupBy(oldLogMessage => oldLogMessage.ChannelId)
            .Select(oldLogMessages => new
            {
                ChannelId = oldLogMessages.Key, MessageIds = oldLogMessages.Select(x => x.Id).ToArray()
            }).AsAsyncEnumerable()
            .Select(async (channel, token) =>
            {
                token.ThrowIfCancellationRequested();
                DiscordChannel? discordChannel = null;
                try
                {
                    discordChannel = await discordClient.GetChannelOrDefaultAsync(channel.ChannelId);
                }
                catch (UnauthorizedException) { }

                return new
                {
                    DiscordChannel = discordChannel,
                    DatabaseChannel = channel
                };
            })
            .SelectMany(channelInfo =>
                channelInfo.DatabaseChannel.MessageIds
                    .ToAsyncEnumerable()
                    .Select(async (messageId, token) =>
                        await DeleteMessageAsync(channelInfo.DiscordChannel, messageId, token))
            ).ToArrayAsync(cancellationToken);

        await DeleteOldMessagesAsync(dbContext, cancellationToken);
        if (this._lastHistoryTrim is not { } lastTrim || timeProvider.GetUtcNow() - lastTrim >= _historyTrimInterval)
        {
            await TrimUserHistoryAsync(dbContext, cancellationToken);
            this._lastHistoryTrim = timeProvider.GetUtcNow();
        }

        await UpdateOldGrimoireLogEntries(dbContext, oldLogMessages, cancellationToken);
    }

    private static async Task<DeleteMessageResult> DeleteMessageAsync(DiscordChannel? channel, MessageId messageId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (channel is null)
                return new DeleteMessageResult { WasSuccessful = false, MessageId = messageId };
            var message = await channel.GetMessageOrDefaultAsync(messageId).WaitAsync(cancellationToken);
            if (message is null)
                return new DeleteMessageResult { WasSuccessful = false, MessageId = messageId };
            await message.DeleteAsync().WaitAsync(cancellationToken);
            return new DeleteMessageResult { WasSuccessful = true, MessageId = messageId };
        }
        catch (Exception)
        {
            return new DeleteMessageResult { WasSuccessful = false, MessageId = messageId };
        }
    }

    private static async Task UpdateOldGrimoireLogEntries(GrimoireDbContext grimoireDbContext,
        ICollection<DeleteMessageResult> deleteMessageResults, CancellationToken cancellationToken)
    {
        var successMessages = deleteMessageResults
            .Where(x => x.WasSuccessful)
            .Select(x => x.MessageId)
            .ToArray();

        if (successMessages.Length != 0)
            await grimoireDbContext.OldLogMessages
                .Where(message => successMessages.Contains(message.Id))
                .ExecuteDeleteAsync(cancellationToken);


        var erroredMessages = deleteMessageResults
            .Where(x => !x.WasSuccessful)
            .Select(x => x.MessageId)
            .ToArray();

        if (erroredMessages.Length != 0)
        {
            await grimoireDbContext.OldLogMessages
                .Where(message => erroredMessages.Contains(message.Id))
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.TimesTried, p => p.TimesTried + 1),
                    cancellationToken);

            await grimoireDbContext.OldLogMessages
                .Where(x => x.TimesTried >= 3)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    internal static async Task DeleteOldMessagesAsync(GrimoireDbContext grimoireDbContext,
        CancellationToken cancellationToken)
    {
        var oldDate = DateTimeOffset.UtcNow - TimeSpan.FromDays(31);
        await grimoireDbContext.Messages
            .Where(x => x.CreatedTimestamp <= oldDate)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Keeps the newest three avatars, nicknames and usernames of each member.</summary>
    private static async Task TrimUserHistoryAsync(GrimoireDbContext grimoireDbContext,
        CancellationToken cancellationToken)
    {
        await grimoireDbContext.Avatars
            .Select(x => new { x.GuildId, x.UserId })
            .Distinct()
            .SelectMany(x => grimoireDbContext.Avatars
                .Where(avatar => avatar.UserId == x.UserId && avatar.GuildId == x.GuildId)
                .OrderByDescending(avatar => avatar.Timestamp)
                .Skip(3).ToList())
            .ExecuteDeleteAsync(cancellationToken);

        await grimoireDbContext.ServerDisplayNameHistory
            .Select(x => new { x.GuildId, x.UserId })
            .Distinct()
            .SelectMany(x => grimoireDbContext.ServerDisplayNameHistory
                .Where(y => y.UserId == x.UserId && y.GuildId == x.GuildId)
                .OrderByDescending(nicknameHistory => nicknameHistory.Timestamp)
                .Skip(3).ToList())
            .ExecuteDeleteAsync(cancellationToken);

        await grimoireDbContext.UsernameHistory
            .Select(x => x.UserId)
            .Distinct()
            .SelectMany(x => grimoireDbContext.UsernameHistory
                .Where(y => y.UserId == x)
                .OrderByDescending(usernameHistory => usernameHistory.Timestamp)
                .Skip(3).ToList())
            .ExecuteDeleteAsync(cancellationToken);
    }

    private readonly struct DeleteMessageResult
    {
        public bool WasSuccessful { get; init; }
        public MessageId MessageId { get; init; }
    }
}
