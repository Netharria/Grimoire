// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling;

/// <summary>Posts a member's new level to the level-up log; nothing when that log is off.</summary>
public static class AnnounceLevel<RT>
    where RT : Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(MemberSnapshot member, Level level, DateTimeOffset at) =>
        GuildLogs<RT>.Post(AnnounceLevel.LevelUp(member, level, at));
}

public static class AnnounceLevel
{
    /// <summary>The level-up log's post.</summary>
    [Pure]
    public static GuildLogMessage LevelUp(MemberSnapshot member, Level level, DateTimeOffset at) =>
        GuildLogMessage.Embed(
            member.Guild,
            GuildLogType.Leveling,
            at,
            new DiscordEmbedBuilder()
                .WithColor(GrimoireColor.Purple)
                .WithAuthor(member.User.Username.Value)
                .WithDescription($"{MentionText.Of(member.User.Id)} has leveled to level {level}.")
                .WithFooter($"{member.User.Id.Value}")
                .WithTimestamp(at)
                .Build()
        );
}
