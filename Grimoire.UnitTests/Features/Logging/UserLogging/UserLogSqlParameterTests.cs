// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Data;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.UserLogging.UserLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

public sealed class UserLogSqlParameterTests
{
    private static object? Parameter(Sql sql, string name) =>
        sql.Parameters!.GetType().GetProperty(name)!.GetValue(sql.Parameters);

    [Theory]
    [InlineData(ProfileField.Username, true, false, false)]
    [InlineData(ProfileField.DisplayName, false, true, false)]
    [InlineData(ProfileField.Avatar, false, false, true)]
    public void Record_AsksOnlyForTheFieldsGiven(
        ProfileField field,
        bool username,
        bool displayName,
        bool avatar
    )
    {
        var sql = UserLogSql.Record(Profile(), [field], At);

        Parameter(sql, "WriteUsername").ShouldBe(username);
        Parameter(sql, "WriteDisplayName").ShouldBe(displayName);
        Parameter(sql, "WriteAvatar").ShouldBe(avatar);
    }

    [Fact]
    public void RecordMany_SendsEachMemberOnlyToTheTablesItsFieldsName()
    {
        var other = Profile("other", "Other", avatar: "def") with { User = new UserId(41) };
        var sql = UserLogSql.RecordMany(
            Guild,
            [
                (Profile(), Seq(ProfileField.Username)),
                (other, Seq(ProfileField.DisplayName, ProfileField.Avatar)),
            ],
            At
        );

        Parameter(sql, "UsernameUsers").ShouldBe(new[] { (long)TheMember.Value });
        Parameter(sql, "Usernames").ShouldBe(new[] { "user1" });
        Parameter(sql, "DisplayNameUsers").ShouldBe(new[] { 41L });
        Parameter(sql, "DisplayNames").ShouldBe(new[] { "Other" });
        Parameter(sql, "AvatarUsers").ShouldBe(new[] { 41L });
        Parameter(sql, "Avatars").ShouldBe(new[] { UserAvatar("def") });
    }

    [Fact]
    public void LatestRow_TellsNoRowFromALegacyNullFromAName()
    {
        new UserLogSql.LatestRow(None, false, None, None)
            .ToStored()
            .DisplayName.ShouldBeOfType<StoredDisplayName.Missing>();
        new UserLogSql.LatestRow(None, true, None, None)
            .ToStored()
            .DisplayName.ShouldBeOfType<StoredDisplayName.LegacyNoNickname>();
        new UserLogSql.LatestRow(None, true, DisplayName.FromDiscord("n"), None)
            .ToStored()
            .DisplayName.ShouldBe(Name("n"));
    }

    [Theory]
    [InlineData("invite")]
    [InlineData("vanity")]
    [InlineData("cannot_see")]
    [InlineData("unknown")]
    [InlineData("several")]
    public void InviteUsed_HasABoundedTag(string tag)
    {
        Seq<InviteUsed> all =
        [
            new InviteUsed.Invite(InviteUrl.FromDiscord("u"), 1, None),
            new InviteUsed.Vanity(),
            new InviteUsed.CannotSee(),
            new InviteUsed.Unknown(),
            new InviteUsed.Several([InviteUrl.FromDiscord("u")], 2),
        ];

        all.Map(invite => invite.Tag).ShouldContain(tag);
    }
}
