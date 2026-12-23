// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Logging.Settings;

/// <summary>The message log's three logs: each one's type, name, needs and colour, and their View order.</summary>
public static class MessageLogs
{
    public const string Title = "Message log settings";

    public static LogChannelKind Delete { get; } =
        LogChannelKind.For(GuildLogType.MessageDeleted, "the delete log", GrimoireColor.Purple);

    public static LogChannelKind BulkDelete { get; } =
        LogChannelKind.For(
            GuildLogType.BulkMessageDeleted,
            "the bulk delete log",
            GrimoireColor.Purple
        );

    public static LogChannelKind Edit { get; } =
        LogChannelKind.For(GuildLogType.MessageEdited, "the edit log", GrimoireColor.Purple);

    public static LogChannelKind Reaction { get; } =
        LogChannelKind.For(
            GuildLogType.ReactionRemoved,
            "the reaction removal log",
            GrimoireColor.Purple
        );

    public static Seq<LogListing> All { get; } =
    [
        new("Delete log", Delete),
        new("Bulk delete log", BulkDelete),
        new("Edit log", Edit),
        new("Reaction removal log", Reaction),
    ];

    [Pure]
    public static LogChannelKind Of(MessageLogSetting setting) =>
        setting switch
        {
            MessageLogSetting.DeleteLog => Delete,
            MessageLogSetting.BulkDeleteLog => BulkDelete,
            MessageLogSetting.EditLog => Edit,
            MessageLogSetting.ReactionLog => Reaction,
            _ => throw new InvariantViolationException($"Unknown message log setting {setting}."),
        };
}

public enum MessageLogSetting
{
    [ChoiceDisplayName("Delete Message Log")]
    DeleteLog,

    [ChoiceDisplayName("Bulk Delete Message Log")]
    BulkDeleteLog,

    [ChoiceDisplayName("Edit Message Log")]
    EditLog,

    [ChoiceDisplayName("Quick Reaction Removal Log")]
    ReactionLog,
}

/// <summary>A log as a settings View lists it: its label and its kind.</summary>
public sealed record LogListing(string Label, LogChannelKind Kind);

/// <summary>The user log's five logs: each one's type, name, needs and colour, and their View order.</summary>
public static class UserLogs
{
    public const string Title = "User log settings";

    public static LogChannelKind Join { get; } =
        LogChannelKind.For(GuildLogType.UserJoined, "the join log", GrimoireColor.Purple);

    public static LogChannelKind Leave { get; } =
        LogChannelKind.For(GuildLogType.UserLeft, "the leave log", GrimoireColor.Purple);

    public static LogChannelKind Username { get; } =
        LogChannelKind.For(GuildLogType.UsernameUpdated, "the username log", GrimoireColor.Purple);

    public static LogChannelKind Nickname { get; } =
        LogChannelKind.For(GuildLogType.NicknameUpdated, "the nickname log", GrimoireColor.Purple);

    public static LogChannelKind Avatar { get; } =
        LogChannelKind.For(GuildLogType.AvatarUpdated, "the avatar log", GrimoireColor.Purple);

    public static Seq<LogListing> All { get; } =
    [
        new("Join log", Join),
        new("Leave log", Leave),
        new("Username log", Username),
        new("Nickname log", Nickname),
        new("Avatar log", Avatar),
    ];

    [Pure]
    public static LogChannelKind Of(UserLogSetting setting) =>
        setting switch
        {
            UserLogSetting.JoinLog => Join,
            UserLogSetting.LeaveLog => Leave,
            UserLogSetting.UsernameLog => Username,
            UserLogSetting.NicknameLog => Nickname,
            UserLogSetting.AvatarLog => Avatar,
            _ => throw new InvariantViolationException($"Unknown user log setting {setting}."),
        };
}

public enum UserLogSetting
{
    [ChoiceDisplayName("Joined Server Log")]
    JoinLog,

    [ChoiceDisplayName("Left Server Log")]
    LeaveLog,

    [ChoiceDisplayName("Username Change Log")]
    UsernameLog,

    [ChoiceDisplayName("Nickname Change Log")]
    NicknameLog,

    [ChoiceDisplayName("Avatar Change Log")]
    AvatarLog,
}
