// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Utilities;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;

namespace Grimoire.Features.Logging.MessageLogging;

public sealed class BulkMessageDeletedEvent(
    IDbContextFactory<GrimoireDbContext> dbContextFactory,
    SettingsModule settingsModule,
    GuildLog guildLog)
    : IEventHandler<MessagesBulkDeletedEventArgs>
{
    public async Task HandleEventAsync(DiscordClient sender, MessagesBulkDeletedEventArgs args)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (args.Guild is null) return;

        if (!await settingsModule.IsModuleEnabled(Module.MessageLog, args.Guild.GetGuildId())
                .OrDefaultDuringMigration(false))
            return;

        var messageIds = args.Messages.Select(x => x.GetMessageId()).ToHashSet();
        var guildId = args.Guild.GetGuildId();

        await using var dbContext = await dbContextFactory.CreateDbContextAsync();

        var messages = await dbContext.Messages
            .AsNoTracking()
            .Where(m => m.GuildId == guildId && messageIds.Contains(m.Id))
            .OrderBy(m => m.Id)
            .Select(m => new MessageDto
            {
                MessageId = m.Id,
                UserId = m.UserId,
                // ReSharper disable once AccessToDisposedClosure
                Username = dbContext.UsernameHistory
                    .Where(h => h.UserId == m.UserId)
                    .OrderByDescending(h => h.Timestamp)
                    .Select(h => (Username?)h.Username)
                    .FirstOrDefault(),
                Content = m.MessageHistory
                    .OfType<MessageHistoryContentEntry>()
                    .OrderByDescending(h => h.Timestamp)
                    .Select(h => (MessageContent?)h.Content)
                    .FirstOrDefault(),
                Attachments = m.Attachments.Select(a => a.AttachmentUrl.Value).ToArray()
            })
            .ToArrayAsync();

        if (messages.Length == 0)
            return;

        await dbContext.MessageHistory.AddRangeAsync(
            messages.Select(x =>
                new MessageDeletedEntry
                {
                    MessageId = x.MessageId, Timestamp = DateTimeOffset.UtcNow
                }));
        await dbContext.SaveChangesAsync();

        await guildLog.SendLogMessageAsync(guildId, GuildLogType.BulkMessageDeleted,
            () => ValueTask.FromResult<GuildLogMessageBase>(new GuildLogMessageCustomMessage
            {
                GuildId = guildId,
                GuildLogType = GuildLogType.BulkMessageDeleted,
                Message = new DiscordMessageBuilder()
                    .AddEmbed(new DiscordEmbedBuilder()
                        .WithTitle("Bulk Message Delete")
                        .WithDescription($"**Message Count:** {messages.Length}\n" +
                                         $"**Channel:** {args.Channel.Mention}\n" +
                                         "Full message dump attached.")
                        .WithColor(GrimoireColor.Red))
                    .AddFile($"{DateTime.UtcNow:r}.md", BuildBulkMessageLogFile(messages))
            }));
    }

    /// <summary>
    ///     A Markdown dump in message order, naming each author from username history without lookups. Each message's
    ///     text is in a code block, so it's shown exactly as written and can't change the file's formatting.
    /// </summary>
    private static MemoryStream BuildBulkMessageLogFile(IReadOnlyCollection<MessageDto> messages)
        => new(Encoding.UTF8.GetBytes(BulkMessageLogFile(messages)));

    internal static string BulkMessageLogFile(IReadOnlyCollection<MessageDto> messages)
    {
        var text = new StringBuilder("# Bulk message delete\n\n")
            .Append(messages.Count).Append(messages.Count == 1 ? " message\n\n" : " messages\n\n");
        foreach (var msg in messages)
        {
            text.Append("**").Append(MarkdownText.Escape(msg.Username?.Value ?? "Unknown User")).Append("** (`")
                .Append(msg.UserId).Append("`) · message `").Append(msg.MessageId).Append("`\n\n")
                .Append(MarkdownText.Fence(msg.Content?.Content ?? string.Empty));
            if (msg.Attachments.Length > 0)
                text.Append("\nAttachments:\n\n").AppendJoin(string.Empty, msg.Attachments.Select(url => $"- <{url}>\n"));
            text.Append('\n');
        }

        return text.ToString();
    }

    internal sealed record MessageDto
    {
        public required UserId UserId { get; init; }
        public required Username? Username { get; init; }
        public required MessageId MessageId { get; init; }
        public required MessageContent? Content { get; init; }
        public required string[] Attachments { get; init; }
    }
}
