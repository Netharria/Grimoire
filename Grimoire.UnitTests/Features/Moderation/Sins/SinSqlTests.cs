// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.PublishSins;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

/// <summary>The pure half of the sin insert; the SQL itself runs in the integration tests.</summary>
public sealed class SinSqlTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Insert_IsAWrite_NamedForTheFakeAndTheSpan()
    {
        var sql = SinSql.Insert(
            NewSin.Kick(new ModerationActor.System(), new UserId(1), new GuildId(2), _at, None)
        );

        (sql.Name, sql.IsRead).ShouldBe(("Sins.Insert", false));
        sql.ParameterNames.ShouldBe(["User", "Guild", "Actor", "Type", "At", "Reason"]);
    }

    [Fact]
    public void Insert_SendsTheTypeAsItsNumber_AndTheSystemAsNull_AndNoReasonAsNull()
    {
        var parameters = SinSql
            .Insert(
                NewSin.Kick(new ModerationActor.System(), new UserId(1), new GuildId(2), _at, None)
            )
            .Parameters!;

        (
            Value(parameters, "Type"),
            Value(parameters, "Actor"),
            Value(parameters, "Reason")
        ).ShouldBe(((int)SinType.Kick, null, null));
    }

    [Fact]
    public void Insert_SendsAModeratorsId_AndTheReasonsText()
    {
        var parameters = SinSql
            .Insert(
                NewSin.Warn(
                    new ModerationActor.Moderator(new ModeratorId(30)),
                    new UserId(1),
                    new GuildId(2),
                    _at,
                    ModerationReason.Create("be nice").ShouldSucceed()
                )
            )
            .Parameters!;

        (Value(parameters, "Actor"), Value(parameters, "Reason")).ShouldBe((30L, "be nice"));
    }

    /// <summary>Reads are retried and writes never are, so each statement's kind matters.</summary>
    [Fact]
    public void TheReads_AreReads_AndTheWrites_Writes()
    {
        var guild = new GuildId(2);
        var sin = new SinId(7);
        var reason = ModerationReason.Create("x").ShouldSucceed();
        Seq(
                (SinSql.Find(guild, sin), true),
                (SinSql.ForUser(guild, new UserId(1), None), true),
                (SinSql.CountsByModerator(guild, new ModeratorId(3)), true),
                (SinSql.Pardon(guild, sin, new ModeratorId(3), reason, _at), false),
                (SinSql.AddReason(guild, sin, new ModerationActor.System(), reason, _at), false),
                (SinSql.Forget(guild, sin), false),
                (PublishSql.Stored(sin, PublishType.Ban), true),
                (PublishSql.Remember(sin, PublishType.Ban, new MessageId(4)), false)
            )
            .Iter(pair => pair.Item1.IsRead.ShouldBe(pair.Item2, pair.Item1.Name));
    }

    [Fact]
    public void ForUser_SendsNoTypeAsNull_AndATypeAsItsNumber()
    {
        Value(SinSql.ForUser(new GuildId(2), new UserId(1), None).Parameters!, "Type")
            .ShouldBeNull();
        Value(SinSql.ForUser(new GuildId(2), new UserId(1), SinType.Ban).Parameters!, "Type")
            .ShouldBe((int)SinType.Ban);
    }

    [Fact]
    public void Publish_SendsTheTypeAsItsNumber()
    {
        Value(PublishSql.Stored(new SinId(7), PublishType.Kick).Parameters!, "Type")
            .ShouldBe((int)PublishType.Kick);
    }

    private static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
