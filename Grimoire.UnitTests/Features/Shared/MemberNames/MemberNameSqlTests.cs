// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.MemberNames;

namespace Grimoire.UnitTests.Features.Shared.MemberNames;

public sealed class MemberNameSqlTests
{
    [Fact]
    public void The_joins_read_the_given_user_in_the_given_guild()
    {
        var joins = MemberNameSql.Joins("u.\"User\"", "@Guild");

        joins.ShouldContain("WHERE h.\"UserId\" = u.\"User\" AND h.\"GuildId\" = @Guild");
        joins.ShouldContain(") names_display ON true");
        joins.ShouldContain(") names_user ON true");
    }
}
