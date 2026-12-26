// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.UnitTests.Features.Shared.MemberNames;

public sealed class MemberNameWithIdTests
{
    private static readonly UserId _user = new(42);

    [Theory]
    [InlineData("Mara", "mara_s", "Mara (mara\\_s, 42)")]
    [InlineData("mara", "mara", "mara (42)")]
    [InlineData("Mara", null, "Mara (42)")]
    [InlineData(null, "mara", "mara (42)")]
    [InlineData(" ", "mara", "mara (42)")]
    public void A_member_is_named_with_their_id(string? display, string? username, string named) =>
        MemberNameWithId.Of(Optional(display), Optional(username), _user).ShouldBe(Some(named));

    [Fact]
    public void A_member_with_neither_name_is_not_named() =>
        MemberNameWithId.Of(None, None, _user).IsNone.ShouldBeTrue();

    [Fact]
    public void A_deleted_account_is_named_as_deleted() =>
        MemberNameWithId
            .Of(Some("Mara"), Some("deleted_user_0123456789ab"), _user)
            .ShouldBe(Some($"{MemberName.Deleted} (42)"));
}

public sealed class MemberNamesTests
{
    private static readonly GuildId _guild = new(1);
    private static readonly UserId _named = new(40);
    private static readonly UserId _unnamed = new(41);

    private static async Task<HashMap<UserId, string>> Read(TestEnv env, params UserId[] users)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return (
            await MemberNames<GrimoireRuntime>
                .Of(_guild, toSeq(users))
                .RunAsync(env.Runtime, linked.Env)
        ).ShouldSucceed();
    }

    [Fact]
    public async Task Members_with_a_stored_name_are_named()
    {
        var env = new TestEnv();
        env.Database.Returns(
            MemberNameSql.OfName,
            new MemberNameSql.Named(_named, "Mara", "mara_s"),
            new MemberNameSql.Named(_unnamed, null, null)
        );

        var names = await Read(env, _named, _unnamed);

        names.ShouldBe(HashMap((_named, "Mara (mara\\_s, 40)")));
    }

    [Fact]
    public async Task No_members_reads_nothing()
    {
        var env = new TestEnv();

        (await Read(env)).IsEmpty.ShouldBeTrue();

        env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_read_names_nobody_and_is_logged()
    {
        var env = new TestEnv();
        env.Database.Fails(MemberNameSql.OfName, new Invalid("bad statement"));

        (await Read(env, _named)).IsEmpty.ShouldBeTrue();

        env.Log.Entries.Single().Level.ShouldBe(LogLevel.Warning);
    }
}
