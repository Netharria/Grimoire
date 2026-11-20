// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

/// <summary>The pure half of the sin insert (spec 3.2, section 6); the SQL itself runs in the integration tests.</summary>
public sealed class SinSqlTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Insert_IsAWrite_NamedForTheFakeAndTheSpan()
    {
        var sql = SinSql.Insert(NewSin.Kick(new ModerationActor.System(), new UserId(1), new GuildId(2), At, None));

        (sql.Name, sql.IsRead).ShouldBe(("Sins.Insert", false));
        sql.ParameterNames.ShouldBe(["User", "Guild", "Actor", "Type", "At", "Reason"]);
    }

    [Fact]
    public void Insert_SendsTheTypeAsItsNumber_AndTheSystemAsNull_AndNoReasonAsNull()
    {
        var parameters = SinSql.Insert(NewSin.Kick(new ModerationActor.System(), new UserId(1), new GuildId(2), At,
            None)).Parameters!;

        (Value(parameters, "Type"), Value(parameters, "Actor"), Value(parameters, "Reason"))
            .ShouldBe(((object?)(int)SinType.Kick, (object?)null, (object?)null));
    }

    [Fact]
    public void Insert_SendsAModeratorsId_AndTheReasonsText()
    {
        var parameters = SinSql.Insert(NewSin.Warn(new ModerationActor.Moderator(new ModeratorId(30)), new UserId(1),
            new GuildId(2), At, ModerationReason.Create("be nice").ShouldSucceed())).Parameters!;

        (Value(parameters, "Actor"), Value(parameters, "Reason")).ShouldBe(((object?)30L, (object?)"be nice"));
    }

    private static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
