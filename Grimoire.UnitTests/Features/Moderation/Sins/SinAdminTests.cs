// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Sins.SinFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

/// <summary>/Pardon, /Reason and /Forget against the fake runtime.</summary>
public sealed class SinAdminTests
{
    private const string FindCall = "db Sins.Find";
    private readonly TestEnv _env = new();

    private Task<Fin<Reply>> Pardon(string reason = "they apologised") =>
        this._env.Run(
            Pardon<CommandRuntime>.Run(
                PardonRequest
                    .Validate(Slash("Pardon"), new PardonInput(Call(), SinNumber, reason))
                    .ShouldSucceed()
            )
        );

    private Task<Fin<Reply>> UpdateReason(string reason = "spamming links") =>
        this._env.Run(
            UpdateReason<CommandRuntime>.Run(
                UpdateReasonRequest
                    .Validate(Slash("Reason"), new UpdateReasonInput(Call(), SinNumber, reason))
                    .ShouldSucceed()
            )
        );

    private Task<Fin<Reply>> Forget() =>
        this._env.Run(
            Forget<CommandRuntime>.Run(
                ForgetRequest
                    .Validate(Slash("Forget"), new ForgetInput(Call(), SinNumber))
                    .ShouldSucceed()
            )
        );

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankReason_IsRefused(string reason)
    {
        PardonRequest
            .Validate(Slash("Pardon"), new PardonInput(Call(), SinNumber, reason))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("The reason can't be empty.");
        UpdateReasonRequest
            .Validate(Slash("Reason"), new UpdateReasonInput(Call(), SinNumber, reason))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("The reason can't be empty.");
    }

    [Fact]
    public void ATooLongReason_GetsTheReasonsOwnMessage()
    {
        PardonRequest
            .Validate(Slash("Pardon"), new PardonInput(Call(), SinNumber, new string('a', 1001)))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Reason must be 1–1000 non-whitespace characters.");
    }

    [Fact]
    public void OutsideAGuild_IsInvalid()
    {
        var invocation = Slash("Forget") with { Guild = None };

        ForgetRequest
            .Validate(invocation, new ForgetInput(Call(), SinNumber))
            .ShouldFail()
            .ShouldBeOfType<Invalid>();
    }

    [Fact]
    public async Task AFirstPardon_IsWritten_RepliedAndLogged_WithTheSameEmbed()
    {
        this._env.Database.Returns("Sins.Find", Found())
            .Returns("Sins.Pardon", new SinSql.PardonRow(true, true));

        var reply = await this.Pardon().ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([FindCall, "db Sins.Pardon"]);
        reply.Embed.Author!.Name.ShouldBe("Pardoned");
        (
            Field(reply.Embed, "User"),
            Field(reply.Embed, "Sin Id"),
            Field(reply.Embed, "Moderator"),
            Field(reply.Embed, "Reason")
        ).ShouldBe(("<@40>", "**7**", "<@30>", "they apologised"));
        var log = reply.Log.ShouldBeSome();
        (log.Guild, log.Type, log.At).ShouldBe((Guild, GuildLogType.Moderation, At));
        log.Message.Embeds.ShouldHaveSingleItem().Author!.Name.ShouldBe("Pardoned");
        var parameters = this._env.Database.Calls[1].Parameters!;
        (
            Value(parameters, "Moderator"),
            Value(parameters, "Reason"),
            Value(parameters, "At"),
            Value(parameters, "Guild")
        ).ShouldBe((new ModeratorId(Moderator.Value), "they apologised", At, Guild));
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ModerationActions
            && count.Tags.Find(ModerationTelemetry.ModerationAction) == Some((object)"pardon")
        );
    }

    /// <summary>A re-pardon says so; the log is headed "Pardon reason changed" with both reasons.</summary>
    [Fact]
    public async Task ARePardon_SaysTheReasonWasUpdated_AndLogsTheChange()
    {
        this._env.Database.Returns(
                "Sins.Find",
                Found(pardonedAt: At.AddDays(-1), pardonReason: "first")
            )
            .Returns("Sins.Pardon", new SinSql.PardonRow(true, false));

        var reply = await this.Pardon("second").ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe("Pardon reason updated");
        (Field(reply.Embed, "Previous reason"), Field(reply.Embed, "Reason")).ShouldBe(
            ("first", "second")
        );
        var log = reply.Log.ShouldBeSome().Message.Embeds.ShouldHaveSingleItem();
        log.Author!.Name.ShouldBe("Pardon reason changed");
        Field(log, "Previous reason").ShouldBe("first");
    }

    [Fact]
    public async Task ARePardonOfALegacyPardonWithNoReason_ShowsNoReasonGiven()
    {
        this._env.Database.Returns("Sins.Find", Found(pardonedAt: At.AddDays(-1)))
            .Returns("Sins.Pardon", new SinSql.PardonRow(true, false));

        Field((await this.Pardon().ShouldSucceed()).Embed, "Previous reason")
            .ShouldBe("No reason given");
    }

    [Fact]
    public async Task AnUnknownSin_IsNotFound_AndNothingIsWritten()
    {
        this._env.Database.Returns<SinSql.FoundRow>("Sins.Find");

        (await this.Pardon())
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("Could not find a sin with that ID.");

        this._env.Journal.Entries.ShouldBe([FindCall]);
    }

    /// <summary>Forgotten between the lookup and the write: the statement finds no sin.</summary>
    [Fact]
    public async Task ASinForgottenSinceTheLookup_IsNotFound()
    {
        this._env.Database.Returns("Sins.Find", Found())
            .Returns("Sins.Pardon", new SinSql.PardonRow(false, false));

        (await this.Pardon()).ShouldFail().ShouldBeOfType<NotFound>();
    }

    [Fact]
    public async Task AFailedWrite_IsUnavailable_AndNeverRetried()
    {
        this._env.Database.Returns("Sins.Find", Found())
            .Fails("Sins.Pardon", new Unavailable("The database could not be reached."));

        (await this.Pardon()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.Count(entry => entry == "db Sins.Pardon").ShouldBe(1);
    }

    [Fact]
    public async Task AReason_IsWritten_AndShowsTheOldOne()
    {
        this._env.Database.Returns("Sins.Find", Found(reason: "rude"))
            .Returns("Sins.AddReason", true);

        var reply = await this.UpdateReason().ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe("Reason updated");
        (Field(reply.Embed, "Previous reason"), Field(reply.Embed, "Reason")).ShouldBe(
            ("rude", "spamming links")
        );
        reply.Log.ShouldBeSome().Type.ShouldBe(GuildLogType.Moderation);
        var parameters = this._env.Database.Calls[1].Parameters!;
        (Value(parameters, "Actor"), Value(parameters, "Reason")).ShouldBe((30L, "spamming links"));
    }

    [Fact]
    public async Task AReasonForAnUnknownSin_IsNotFound()
    {
        this._env.Database.Returns<SinSql.FoundRow>("Sins.Find");

        (await this.UpdateReason()).ShouldFail().ShouldBeOfType<NotFound>();
    }

    [Fact]
    public async Task AReasonForASinForgottenSinceTheLookup_IsNotFound()
    {
        this._env.Database.Returns("Sins.Find", Found()).Returns("Sins.AddReason", false);

        (await this.UpdateReason()).ShouldFail().ShouldBeOfType<NotFound>();
    }

    [Fact]
    public async Task AForget_Deletes_RepliesAndLogs()
    {
        this._env.Database.Returns("Sins.Find", Found()).Affects("Sins.Forget", 1);

        var reply = await this.Forget().ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([FindCall, "db Sins.Forget"]);
        reply.Embed.Author!.Name.ShouldBe("Sin forgotten");
        (
            Field(reply.Embed, "User"),
            Field(reply.Embed, "Sin Id"),
            Field(reply.Embed, "Moderator")
        ).ShouldBe(("<@40>", "**7**", "<@30>"));
        reply.Embed.Description.ShouldBeNull();
        reply.Log.IsSome.ShouldBeTrue();
    }

    /// <summary>The public post isn't removed, and the reply says so.</summary>
    [Fact]
    public async Task ForgettingAPublishedSin_SaysThePostStays()
    {
        this._env.Database.Returns("Sins.Find", Found(published: true)).Affects("Sins.Forget", 1);

        (await this.Forget().ShouldSucceed()).Embed.Description.ShouldBe(
            "Its post in the public ban log stays; delete it there if needed."
        );
    }

    /// <summary>A sin whose mute is still in force can't be forgotten, and nothing is deleted.</summary>
    [Fact]
    public async Task AMuteStillInForce_IsRefused_AndNothingIsDeleted()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Mute, muteInForce: true));

        (await this.Forget())
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                "This sin's mute is still in force. Use `/Unmute` first, then forget it."
            );

        this._env.Journal.Entries.ShouldBe([FindCall]);
    }

    [Fact]
    public async Task AForgetThatDeletesNothing_IsNotFound()
    {
        this._env.Database.Returns("Sins.Find", Found()).Affects("Sins.Forget", 0);

        (await this.Forget()).ShouldFail().ShouldBeOfType<NotFound>();
    }

    [Fact]
    public void TheShownName_IsTheUsername_OrTheMention()
    {
        Found().ToFound().ShownName.ShouldBe("target");
        Found(username: null).ToFound().ShownName.ShouldBe("<@40>");
    }

    /// <summary>Through the boundary, so the root span carries the tag.</summary>
    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task ThePardonsRootSpan_SaysWhetherItWasTheFirst(bool first, string tag)
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        this._env.Database.Returns("Sins.Find", Found())
            .Returns("Sins.Pardon", new SinSql.PardonRow(true, first));

        (
            await this._env.Run(
                CommandBoundary<CommandRuntime>.Run(
                    Slash("Pardon"),
                    Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                    invocation =>
                        PardonRequest.Validate(invocation, new PardonInput(Call(), SinNumber, "x")),
                    Pardon<CommandRuntime>.Run,
                    Module.Moderation
                )
            )
        ).ShouldSucceed();

        this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot)
            .Tagged.Find(ModerationTelemetry.PardonFirst)
            .ShouldBe(Some((object)tag));
    }
}
