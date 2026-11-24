// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using Grimoire.Functional.Boundary;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Features.Moderation.Warn.WarnFixture;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>The shared moderation DM step (spec 3.2, section 3.4), apart from any one command.</summary>
public sealed class ModerationDirectMessagesTests
{
    private static readonly DSharpPlus.Entities.DiscordEmbed _embed =
        new DSharpPlus.Entities.DiscordEmbedBuilder().WithDescription("You have been warned").Build();

    private readonly TestEnv _env = new();

    private Task<Fin<DirectMessageOutcome>> Send(UserSnapshot target, bool member = true) =>
        this._env.Run(ModerationDirectMessages<GrimoireRuntime>.Send("warn", Guild, target,
            member ? Some(MemberOf(target)) : None, _embed));

    [Fact]
    public async Task AMember_IsSent_TheEmbed()
    {
        (await this.Send(User(Target)).ShouldSucceed()).ShouldBeOfType<DirectMessageOutcome.Sent>();

        this._env.Discord.DirectMessages.ShouldHaveSingleItem().Message.Embeds.ShouldHaveSingleItem().Description
            .ShouldBe("You have been warned");
    }

    [Fact]
    public async Task ANonMember_IsNotSentAnything()
    {
        (await this.Send(User(Target), member: false).ShouldSucceed()).ShouldBeOfType<DirectMessageOutcome.NotInServer>();

        this._env.Journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ABot_IsNotSentAnything_EvenAsAMember()
    {
        (await this.Send(User(Target, bot: true)).ShouldSucceed()).ShouldBeOfType<DirectMessageOutcome.Bot>();

        this._env.Journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Forbidden_IsRefused()
    {
        this._env.Discord.Fails("Discord.SendDirectMessage", new Forbidden("closed"));

        (await this.Send(User(Target)).ShouldSucceed()).ShouldBeOfType<DirectMessageOutcome.Refused>();
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("notfound")]
    [InlineData("defect")]
    public async Task AnyOtherFailure_IsFailed_NotAnError(string kind)
    {
        Error error = kind switch
        {
            "unavailable" => FakeDiscord.Outage(),
            "notfound" => new NotFound("That user no longer exists."),
            _ => Error.New(new InvalidOperationException("boom"))
        };
        this._env.Discord.Fails("Discord.SendDirectMessage", error);

        (await this.Send(User(Target)).ShouldSucceed()).ShouldBeOfType<DirectMessageOutcome.Failed>();

        this._env.Alerts.Sent.Count.ShouldBe(kind == "defect" ? 1 : 0);
    }

    // The log line each failure writes: what a moderator's report is traced back with.

    [Fact]
    public async Task Refused_LogsADebugLine_NamingTheActionAndGuild()
    {
        this._env.Discord.Fails("Discord.SendDirectMessage", new Forbidden("closed"));

        await this.Send(User(Target)).ShouldSucceed();

        var entry = this._env.Log.Entries.ShouldHaveSingleItem();
        (entry.Level, entry.Category, entry.Template).ShouldBe((LogLevel.Debug, "Grimoire.Moderation",
            "Could not DM the {Action} details in guild {GuildId}: {Reason}"));
        entry.Args.ShouldBe(["warn", Guild.Value, "closed"]);
    }

    [Fact]
    public async Task AnOutage_LogsAWarning_WithItsCase()
    {
        this._env.Discord.Fails("Discord.SendDirectMessage", FakeDiscord.Outage());

        await this.Send(User(Target)).ShouldSucceed();

        var entry = this._env.Log.Entries.ShouldHaveSingleItem();
        (entry.Level, entry.Category, entry.Template).ShouldBe((LogLevel.Warning, "Grimoire.Moderation",
            "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}"));
        entry.Args.Take(3).ShouldBe(["warn", Guild.Value, CommandOutcome.Unavailable]);
        entry.Exception.IsSome.ShouldBeTrue("the outage keeps its exception for the log");
    }

    [Fact]
    public async Task ADefect_LogsAnError_AndAlertsWithTheActionAndCause()
    {
        this._env.Discord.Fails("Discord.SendDirectMessage", Error.New(new InvalidOperationException("boom")));

        await this.Send(User(Target)).ShouldSucceed();

        var entry = this._env.Log.Entries.ShouldHaveSingleItem();
        (entry.Level, entry.Category, entry.Template).ShouldBe((LogLevel.Error, "Grimoire.Moderation",
            "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}"));
        entry.Args.ShouldBe(["warn", Guild.Value, CommandOutcome.Defect, "boom"]);
        this._env.Alerts.Sent.ShouldHaveSingleItem().Message.ShouldBe("Could not DM the warn details: boom");
    }
}
