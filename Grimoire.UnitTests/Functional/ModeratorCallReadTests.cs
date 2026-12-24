// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Functional;

/// <summary>
///     What the runner reads for a moderator command: the server and the bot, with the invoker the interaction
///     carried, or looked up when it carried none.
/// </summary>
public sealed class ModeratorCallReadTests
{
    private readonly TestEnv _env = new();

    public ModeratorCallReadTests()
    {
        Seed(this._env.Discord);
    }

    private Seq<string> DiscordCalls =>
        toSeq(
            this._env.Journal.Entries.Where(entry =>
                entry.StartsWith("discord ", StringComparison.Ordinal)
            )
        );

    private Task<Fin<ModeratorCallInput>> Read(
        Invocation? invocation = null,
        Option<MemberSnapshot> carried = default
    ) => this._env.Run(ModeratorCallRead<CommandRuntime>.Of(invocation ?? Slash("probe"), carried));

    [Fact]
    public void Of_KeepsTheNameTheOwnerTheInvokerAndTheBot() =>
        ModeratorCallInput
            .Of(new GuildSnapshot(Guild, "Elsewhere", new UserId(5)), TheModerator, TheBot)
            .ShouldBe(
                new ModeratorCallInput(
                    new ActingMembers(TheModerator, TheBot, new UserId(5)),
                    "Elsewhere"
                )
            );

    [Fact]
    public async Task ACarriedInvoker_IsUsedAsCarried_WithoutALookup()
    {
        var carried = TheModerator with { TopRolePosition = 40 };

        (await this.Read(carried: carried))
            .ShouldSucceed()
            .ShouldBe(new ModeratorCallInput(new ActingMembers(carried, TheBot, Owner), GuildName));

        this.DiscordCalls.ShouldBe(["discord Discord.GetGuild", "discord Discord.GetBotMember"]);
    }

    [Fact]
    public async Task WithoutACarriedInvoker_TheServerTheInvokerAndTheBotAreLookedUp_InThatOrder()
    {
        (await this.Read()).ShouldSucceed().ShouldBe(Call());

        this.DiscordCalls.ShouldBe([
            "discord Discord.GetGuild",
            "discord Discord.GetMember",
            "discord Discord.GetBotMember",
        ]);
    }

    [Fact]
    public async Task TheInvoker_IsLookedUpByTheInvocationsUser()
    {
        var other = Member(new UserId(77), 5);
        this._env.Discord.Has(other);

        (await this.Read(Slash("probe") with { User = other.User.Id }))
            .ShouldSucceed()
            .Acting.Invoker.ShouldBe(other);
    }

    [Fact]
    public async Task OutsideAGuild_IsRefused_WithoutACall()
    {
        (await this.Read(Slash("probe") with { Guild = None }))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(ModeratorCall.NotInAGuild);

        this.DiscordCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOutageReadingTheServer_FailsBeforeTheMembersAreAsked()
    {
        this._env.Discord.Fails("Discord.GetGuild", FakeDiscord.Outage());

        (await this.Read()).ShouldFail().ShouldBeOfType<Unavailable>();

        this.DiscordCalls.ShouldAllBe(call => call == "discord Discord.GetGuild");
    }

    [Fact]
    public async Task ALookedUpInvokerWhoLeft_IsToldSo()
    {
        var gone = Member(new UserId(78), 5);

        (await this.Read(Slash("probe") with { User = gone.User.Id }))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("You're no longer in this server.");

        this.DiscordCalls.ShouldNotContain("discord Discord.GetBotMember");
    }

    [Fact]
    public async Task AnOutageReadingTheInvoker_IsAnOutage()
    {
        this._env.Discord.Fails("Discord.GetMember", FakeDiscord.Outage());

        (await this.Read()).ShouldFail().ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task AnOutageReadingTheBot_IsAnOutage()
    {
        this._env.Discord.Fails("Discord.GetBotMember", FakeDiscord.Outage());

        (await this.Read()).ShouldFail().ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task AMissedLookup_IsRetried()
    {
        this._env.Discord.Fails("Discord.GetBotMember", FakeDiscord.Outage(), 1);

        (await this.Read()).ShouldSucceed().ShouldBe(Call());
    }
}
