// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Functional;

/// <summary>Where every moderator command starts: the call, the acting members, and the bot's rank.</summary>
public sealed class ModeratorCallTests
{
    private static Validation<Error, ModeratorCall> Of(
        Invocation? invocation = null,
        MemberSnapshot? invoker = null
    ) => ModeratorCall.Of(invocation ?? Slash("probe"), Call(invoker));

    [Fact]
    public void OutsideAGuild_IsRefused() =>
        Of(Slash("probe") with { Guild = None })
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("This command can only be used in a server.");

    [Fact]
    public void InAGuild_KeepsTheGuild_ItsName_AndWhoIsActing()
    {
        var call = Of().ShouldSucceed();

        (call.Guild, call.GuildName, call.Acting).ShouldBe((Guild, GuildName, Acting()));
    }

    [Fact]
    public void TheTime_IsTheInvocations() => Of().ShouldSucceed().At.ShouldBe(At);

    /// <summary>To the microsecond, as Postgres stores it, for every command.</summary>
    [Fact]
    public void TheTime_IsRoundedDownToTheMicrosecond() =>
        Of(Slash("probe") with { CreatedAt = At.AddTicks(7) }).ShouldSucceed().At.ShouldBe(At);

    [Fact]
    public void TheModerator_IsTheInvoker()
    {
        var acting = Acting(Member(new UserId(77), 5));

        acting.Moderator.ShouldBe(new ModeratorId(77));
        acting.Actor.ShouldBe(new ModerationActor.Moderator(new ModeratorId(77)));
    }

    [Fact]
    public void TheModeratorsName_IsTheInvokersUsername() => Acting().ModeratorName.ShouldBe("mod");

    /// <summary>The bot is at 50 in the fixture; Discord refuses a role at or above it.</summary>
    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    [InlineData(51, false)]
    public void TheBot_CanGiveOnlyARoleBelowItsOwn(int position, bool can) =>
        BotRank
            .CanGive(
                Acting(),
                new RoleSnapshot(
                    new RoleId(400),
                    Guild,
                    "Muted",
                    position,
                    DiscordPermissions.None,
                    false
                )
            )
            .ShouldBe(can);
}
