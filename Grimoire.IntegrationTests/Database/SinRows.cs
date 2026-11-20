// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


namespace Grimoire.IntegrationTests;

/// <summary>
///     Sin rows for seeding the database through EF, for the tests of the readers that still use EF (/SinLog, /Publish,
///     /UserInfo, until 3.6). The domain no longer makes a <see cref="Sin" /> (DD-4, spec 3.2); a test that needs one
///     in the database builds the row here.
/// </summary>
internal static class SinRows
{
    public static Sin Warn(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at) =>
        Row(SinType.Warn, actor, user, guild, at);

    public static Sin Mute(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at) =>
        Row(SinType.Mute, actor, user, guild, at);

    public static Sin Ban(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at) =>
        Row(SinType.Ban, actor, user, guild, at);

    public static Sin Kick(ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at) =>
        Row(SinType.Kick, actor, user, guild, at);

    private static Sin Row(SinType type, ModerationActor actor, UserId user, GuildId guild, DateTimeOffset at) =>
        new() { Actor = actor, SinType = type, UserId = user, GuildId = guild, SinOn = at };
}
