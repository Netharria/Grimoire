// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

/// <summary>Rows as the fake database returns them, for the sin commands' pipelines.</summary>
internal static class SinFixture
{
    public static readonly ModeratorId Pardoner = new(31);

    public static ModerationReason Reason(string text) =>
        ModerationReason.Create(text).ShouldSucceed();

    public static Option<ModerationReason> MaybeReason(string? text) => Optional(text).Map(Reason);

    public static SinSql.SinRow Row(
        long id = 7,
        SinType type = SinType.Warn,
        DateTimeOffset? at = null,
        string? reason = "rude",
        long? actor = 30,
        DateTimeOffset? pardonedAt = null,
        string? pardonReason = null
    ) =>
        new(
            id,
            (int)type,
            (long)Target.Value,
            (long)Guild.Value,
            actor,
            at ?? At.AddDays(-1),
            MaybeReason(reason),
            pardonedAt.HasValue ? Some(Pardoner) : None,
            Optional(pardonedAt),
            MaybeReason(pardonReason)
        );

    public static SinSql.FoundRow Found(
        SinType type = SinType.Warn,
        DateTimeOffset? at = null,
        string? reason = "rude",
        DateTimeOffset? pardonedAt = null,
        string? pardonReason = null,
        string? username = "target",
        bool muteInForce = false,
        bool published = false
    )
    {
        var row = Row(SinNumber.Value, type, at, reason, 30, pardonedAt, pardonReason);
        return new SinSql.FoundRow(
            row.Id,
            row.Type,
            row.UserId,
            row.GuildId,
            row.ActorId,
            row.SinOn,
            row.Reason,
            row.PardonedBy,
            row.PardonedAt,
            row.PardonReason,
            Optional(username).Map(Username.FromDiscord),
            muteInForce,
            published
        );
    }
}
