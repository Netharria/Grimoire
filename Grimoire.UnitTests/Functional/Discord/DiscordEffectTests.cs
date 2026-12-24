// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Discord;

/// <summary>What Discord&lt;RT&gt; retries, against the fake.</summary>
public sealed class DiscordEffectTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly ChannelId _channel = new(20);
    private static readonly UserId _user = new(30);

    private readonly TestEnv _env = new();

    private static MemberSnapshot Member { get; } =
        new(
            _guild,
            new UserSnapshot(
                _user,
                Username.FromDiscord("someone"),
                None,
                "https://cdn.test/a.png",
                false
            ),
            None,
            "https://cdn.test/a.png",
            [],
            0,
            DiscordPermissions.None,
            DateTimeOffset.UnixEpoch,
            None
        );

    private int Calls(string operation) =>
        this._env.Journal.Entries.Count(entry => entry == $"discord {operation}");

    [Fact]
    public async Task ALookup_ThatFailsTwiceWithAnOutage_IsRetried_AndSucceeds()
    {
        this._env.Discord.Has(Member).Fails("Discord.GetMember", FakeDiscord.Outage(), 2);

        (await this._env.Run(Discord<GrimoireRuntime>.GetMember(_guild, _user)))
            .ShouldSucceed()
            .ShouldBe(Member);

        this.Calls("Discord.GetMember").ShouldBe(3);
    }

    [Fact]
    public async Task ALookup_ThatKeepsFailing_IsUnavailable_AfterThreeRetries()
    {
        this._env.Discord.Has(Member).Fails("Discord.GetMember", FakeDiscord.Outage());

        (await this._env.Run(Discord<GrimoireRuntime>.GetMember(_guild, _user)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this.Calls("Discord.GetMember").ShouldBe(4);
    }

    [Fact]
    public async Task AMissingMember_IsNotFound_AndNotRetried()
    {
        (await this._env.Run(Discord<GrimoireRuntime>.GetMember(_guild, _user)))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("That member no longer exists.");

        this.Calls("Discord.GetMember").ShouldBe(1);
    }

    [Fact]
    public async Task ARefusal_IsNotRetried()
    {
        this._env.Discord.Has(Member)
            .Fails("Discord.GetMember", FakeDiscord.MissingPermission(_guild, "View Channel"));

        (await this._env.Run(Discord<GrimoireRuntime>.GetMember(_guild, _user)))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        this.Calls("Discord.GetMember").ShouldBe(1);
    }

    [Fact]
    public async Task AnOutageThatIsntTransient_IsNotRetried()
    {
        this._env.Discord.Has(Member).Fails("Discord.GetMember", new Unavailable("rate limited"));

        await this._env.Run(Discord<GrimoireRuntime>.GetMember(_guild, _user));

        this.Calls("Discord.GetMember").ShouldBe(1);
    }

    [Fact]
    public async Task SendingAMessage_IsNeverRetried()
    {
        this._env.Discord.Fails("Discord.SendMessage", FakeDiscord.Outage(), 1);

        (
            await this._env.Run(
                Discord<GrimoireRuntime>.SendMessage(_channel, new DiscordMessageBuilder())
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this.Calls("Discord.SendMessage").ShouldBe(1);
        this._env.Discord.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task SendingADirectMessage_IsNeverRetried()
    {
        this._env.Discord.Fails("Discord.SendDirectMessage", FakeDiscord.Outage(), 1);

        await this._env.Run(
            Discord<GrimoireRuntime>.SendDirectMessage(_user, new DiscordMessageBuilder())
        );

        this.Calls("Discord.SendDirectMessage").ShouldBe(1);
    }

    [Fact]
    public async Task DeletingAMessage_IsRetried()
    {
        this._env.Discord.Fails("Discord.DeleteMessage", FakeDiscord.Outage(), 1);

        (
            await this._env.Run(
                Discord<GrimoireRuntime>.DeleteMessage(_channel, new MessageId(40), "spam")
            )
        ).ShouldSucceed();

        this.Calls("Discord.DeleteMessage").ShouldBe(2);
        this._env.Discord.Deleted.ShouldBe([(_channel, new MessageId(40))]);
    }

    [Fact]
    public async Task ASentMessage_IsKept_WithItsChannel()
    {
        var message = new DiscordMessageBuilder().WithContent("hello");

        (
            await this._env.Run(Discord<GrimoireRuntime>.SendMessage(_channel, message))
        ).ShouldSucceed();

        this._env.Discord.Sent.ShouldBe([(_channel, message)]);
    }
}

public sealed class SnapshotTests
{
    private static UserSnapshot User(Option<string> globalName) =>
        new(
            new UserId(1),
            Username.FromDiscord("user_name"),
            globalName,
            "https://cdn.test/user.png",
            false
        );

    private static MemberSnapshot Member(Option<string> nickname, Option<string> globalName) =>
        new(
            new GuildId(1),
            User(globalName),
            nickname,
            "https://cdn.test/guild.png",
            [],
            0,
            DiscordPermissions.None,
            DateTimeOffset.UnixEpoch,
            None
        );

    [Fact]
    public void TheDisplayName_IsTheNickname_First() =>
        Member(Some("Nick"), Some("Global")).DisplayName.ShouldBe("Nick");

    [Fact]
    public void TheDisplayName_FallsBackToTheGlobalName() =>
        Member(None, Some("Global")).DisplayName.ShouldBe("Global");

    [Fact]
    public void TheDisplayName_FallsBackToTheUsername() =>
        Member(None, None).DisplayName.ShouldBe("user_name");

    [Fact]
    public void AnEmptyNickname_CountsAsNone() =>
        Member(Some(""), None).DisplayName.ShouldBe("user_name");
}
