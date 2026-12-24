// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Domain;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Sins.SinFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

public sealed class SinLogTests
{
    private static readonly UserSnapshot _member = User(Target);
    private static readonly AutoPardonWindow _tenDays = AutoPardonWindow.FromDatabase(
        TimeSpan.FromDays(10)
    );

    private readonly TestEnv _env = new();

    private static Invocation AsMember =>
        Slash("SinLog") with
        {
            User = Target,
            Permissions = DiscordPermissions.None,
        };

    private static Invocation AsModerator =>
        Slash("SinLog") with
        {
            Permissions = new DiscordPermissions(DiscordPermission.ManageMessages),
        };

    private static SinLogInput Input(
        SinQueryType type = SinQueryType.All,
        UserSnapshot? user = null,
        SinLogRange range = SinLogRange.Recent,
        UserSnapshot? invoker = null
    ) => new(type, Optional(user), range, invoker ?? _member);

    private Task<Fin<Reply>> Run(SinLogInput input, Invocation? invocation = null) =>
        this._env.Run(
            ShowSinLog<CommandRuntime>.Run(
                SinLogRequest.Validate(invocation ?? AsModerator, input).ShouldSucceed()
            )
        );

    [Theory]
    [InlineData(SinQueryType.Warn, SinType.Warn)]
    [InlineData(SinQueryType.Mute, SinType.Mute)]
    [InlineData(SinQueryType.Ban, SinType.Ban)]
    [InlineData(SinQueryType.Kick, SinType.Kick)]
    public void EachType_ListsThatType(SinQueryType option, SinType type) =>
        SinLogQuery.Of(option).ShouldBe(new SinLogQuery.Sins(type));

    [Fact]
    public void All_ListsEveryType_AndMod_CountsAModerator()
    {
        SinLogQuery.Of(SinQueryType.All).ShouldBe(new SinLogQuery.Sins(None));
        SinLogQuery.Of(SinQueryType.Mod).ShouldBeOfType<SinLogQuery.ModeratorCounts>();
    }

    [Fact]
    public void NoUser_IsTheInvoker() =>
        SinLogRequest.Validate(AsMember, Input()).ShouldSucceed().Target.ShouldBe(_member);

    [Fact]
    public void AMember_AskingForSomeoneElse_IsRefused()
    {
        SinLogRequest
            .Validate(AsMember, Input(user: User(new UserId(99))))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Message.ShouldBe("You do not have permission to view other users' logs.");
    }

    [Fact]
    public void AModerator_MayAskForAnyone()
    {
        SinLogRequest
            .Validate(AsModerator, Input(user: User(new UserId(99))))
            .ShouldSucceed()
            .Target.Id.ShouldBe(new UserId(99));
    }

    /// <summary>A member's reply is private, and by DM when run as text.</summary>
    [Fact]
    public void AModeratorsReply_IsPublic_AndAMembers_PrivateByDm()
    {
        SinLogRequest.PrivacyOf(AsModerator).ShouldBe(Privacy.Public);
        SinLogRequest.PrivacyOf(AsMember).ShouldBe(Privacy.PrivateByDirectMessage);
    }

    [Fact]
    public void Recent_ListsOnlyInsideTheWindow_AndCountsTheRest()
    {
        var recent = SinStandingTests.Sin(At.AddDays(-1), id: 3);
        var view = SinLogView.Of(
            [
                SinStandingTests.Sin(At.AddDays(-40), type: SinType.Mute, id: 1),
                SinStandingTests.Sin(At.AddDays(-30), type: SinType.Mute, id: 2),
                recent,
            ],
            _tenDays,
            At,
            SinLogRange.Recent
        );

        view.Listed.ShouldBe([new SinLogEntry(recent, new SinStanding.Active())]);
        view.Older.ShouldBe(new SinCounts(0, 2, 0, 0));
        view.HasAny.ShouldBeTrue();
    }

    /// <summary>Older is by when it was committed, whatever the pardon.</summary>
    [Fact]
    public void Recent_CountsAnOldSinPardonedRecently_AsOlder()
    {
        var old = SinStandingTests.Sin(At.AddYears(-5)) with
        {
            Pardon = new SinPardon(Pardoner, At.AddDays(-1), None),
        };

        var view = SinLogView.Of([old], _tenDays, At, SinLogRange.Recent);

        view.Listed.ShouldBeEmpty();
        view.Older.Warns.ShouldBe(1);
    }

    [Fact]
    public void Full_ListsEverySin_WithItsStanding_AndCountsNothing()
    {
        var old = SinStandingTests.Sin(At.AddDays(-30));

        var view = SinLogView.Of([old], _tenDays, At, SinLogRange.Full);

        view.Listed.ShouldBe([new SinLogEntry(old, new SinStanding.Lapsed(At.AddDays(-20)))]);
        view.Older.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void NoSins_HasNone() =>
        SinLogView.Of([], _tenDays, At, SinLogRange.Recent).HasAny.ShouldBeFalse();

    [Fact]
    public async Task ALog_ReadsTheWindow_ThenTheSins_AndListsThem()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(10)),
            }
        );
        this._env.Database.Returns("Sins.ForUser", Row(at: At.AddDays(-1)));

        var reply = await this.Run(Input()).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe(["settings.read Moderation", "db Sins.ForUser"]);
        reply.Embed.Author!.Name.ShouldBe("Sin log for someone");
        reply.Embed.Description.ShouldNotBeNull().ShouldStartWith("**7 : Warn** : ");
        reply.FollowUps.ShouldBeEmpty();
        reply.Log.IsNone.ShouldBeTrue();
        Value(this._env.Database.Calls.Single().Parameters!, "Type").ShouldBeNull();
    }

    [Fact]
    public async Task ATypeFilter_IsSentAsItsNumber()
    {
        this._env.Database.Returns<SinSql.SinRow>("Sins.ForUser");

        await this.Run(Input(SinQueryType.Mute)).ShouldSucceed();

        Value(this._env.Database.Calls.Single().Parameters!, "Type").ShouldBe((int)SinType.Mute);
    }

    [Fact]
    public async Task NoSins_SaysSo()
    {
        this._env.Database.Returns<SinSql.SinRow>("Sins.ForUser");

        (await this.Run(Input()).ShouldSucceed()).Embed.Description.ShouldBe(
            "That user does not have any logs"
        );
    }

    [Fact]
    public async Task OnlyOldSins_SaysNothingRecent_AndSumsThemUp()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(10)),
            }
        );
        this._env.Database.Returns(
            "Sins.ForUser",
            Row(at: At.AddDays(-30)),
            Row(8, at: At.AddDays(-20))
        );

        (await this.Run(Input()).ShouldSucceed()).Embed.Description.ShouldBe(
            "Nothing inside the auto-pardon window.\n\n**Older than the auto-pardon window:** 2 warns. "
                + "Use `show: Full` to list them."
        );
    }

    [Fact]
    public async Task ALongLog_IsPaged_AsFollowUps()
    {
        this._env.Database.Returns(
            "Sins.ForUser",
            Enumerable.Range(1, 40).Select(id => Row(id, reason: new string('x', 200))).ToArray()
        );

        var reply = await this.Run(Input()).ShouldSucceed();

        reply.FollowUps.ShouldNotBeEmpty();
        reply.FollowUps.ShouldAllBe(page => page.Author!.Name == "Sin log for someone");
    }

    [Fact]
    public async Task ASettingsFailure_FailsTheCommand()
    {
        this._env.Settings.Fails<ModerationConfig>(new Unavailable("down"));

        (await this.Run(Input())).ShouldFail().ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task Mod_CountsWhatTheTargetIssued_WithoutReadingTheWindow()
    {
        this._env.Database.Returns(
            "Sins.CountsByModerator",
            new SinSql.CountRow((int)SinType.Ban, 2),
            new SinSql.CountRow((int)SinType.Kick, 1)
        );

        var reply = await this.Run(Input(SinQueryType.Mod, User(Moderator))).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe(["db Sins.CountsByModerator"]);
        reply.Embed.Author!.Name.ShouldBe("Moderation log for someone");
        (
            Field(reply.Embed, "Bans"),
            Field(reply.Embed, "Mutes"),
            Field(reply.Embed, "Warns"),
            Field(reply.Embed, "Kicks")
        ).ShouldBe(("2", "0", "0", "1"));
        Value(this._env.Database.Calls.Single().Parameters!, "Moderator")
            .ShouldBe(new ModeratorId(Moderator.Value));
    }

    [Fact]
    public void Full_WithNoSins_HasNone() =>
        SinLogView.Of([], _tenDays, At, SinLogRange.Full).HasAny.ShouldBeFalse();

    [Fact]
    public void NoOlderSins_AddNoSummaryLine()
    {
        var view = SinLogView.Of([SinStandingTests.Sin(At)], _tenDays, At, SinLogRange.Recent);

        SinLog.Lines(view).ShouldHaveSingleItem().ShouldStartWith("**1 : Warn**");
    }

    [Theory]
    [InlineData(SinQueryType.Warn, "warn")]
    [InlineData(SinQueryType.All, "all")]
    [InlineData(SinQueryType.Mod, "mod")]
    public void EachQuery_HasItsTag(SinQueryType type, string tag) =>
        SinLogQuery.Of(type).Tag.ShouldBe(tag);

    /// <summary>
    ///     A member's text /SinLog runs, and its reply goes by DM; the root span names the query and range.
    /// </summary>
    [Fact]
    public async Task AMembersTextSinLog_IsDelivered_ByDm()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        this._env.Database.Returns("Sins.ForUser", Row(at: At.AddDays(-1)));
        var invocation = AsMember with { Kind = InvocationKind.Text };

        (
            await this._env.Run(
                CommandBoundary<CommandRuntime>.Run(
                    invocation,
                    Eff<CommandRuntime, Privacy>.Pure(SinLogRequest.PrivacyOf(invocation)),
                    call => SinLogRequest.Validate(call, Input(range: SinLogRange.Full)),
                    ShowSinLog<CommandRuntime>.Run,
                    Module.Moderation
                )
            )
        ).ShouldSucceed();

        this._env.Command.Calls.OfType<CommandCall.Replied>()
            .ShouldHaveSingleItem()
            .Delivery.ShouldBe(Delivery.DirectMessage);
        var root = this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot).Tagged;
        (
            root.Find(ModerationTelemetry.SinLogQueryTag),
            root.Find(ModerationTelemetry.SinLogShow)
        ).ShouldBe((Some((object)"all"), Some((object)"full")));
    }
}
