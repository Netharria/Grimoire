// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>Commands for the custom command tests.</summary>
public static class CustomCommandFixture
{
    public static readonly GuildId Guild = new(1UL);
    public static readonly DateTimeOffset Created = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public static CustomCommandName Name(string name) =>
        CustomCommandName.Create(name).ShouldSucceed();

    public static LearnedCommand Plain(string name, string content, CommandAccess? access = null) =>
        new(
            Name(name),
            CommandFormat.PlainText,
            CustomCommandContent.Create(content, ContentLimit.Plain).ShouldSucceed(),
            access ?? CommandAccess.Everyone,
            new ModerationActor.Moderator(new ModeratorId(7UL)),
            Created
        );

    public static LearnedCommand Embedded(string name, string content, string? colour = null) =>
        new(
            Name(name),
            new CommandFormat.Embed(
                Optional(colour).Map(value => CustomCommandEmbedColor.Create(value).ShouldSucceed())
            ),
            CustomCommandContent.Create(content, ContentLimit.Embed).ShouldSucceed(),
            CommandAccess.Everyone,
            new ModerationActor.Moderator(new ModeratorId(7UL)),
            Created
        );
}
