// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Kick;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Kick;

/// <summary>The whole /Kick effect.</summary>
public sealed class KickMemberTests
{
    private const string ReadModeration = "settings.read Moderation";
    private const string SendDm = "discord Discord.SendDirectMessage";
    private const string KickCall = "discord Discord.Kick";
    private const string Insert = "db Sins.Insert";

    private readonly TestEnv _env = new();

    public KickMemberTests()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = MuteRole });
        this._env.Database.Returns("Sins.Insert", SinNumber);
    }

    private Task<Fin<Reply>> Kick(MemberSnapshot target, string? reason = "rude")
    {
        this._env.Discord.Has(target);
        return this._env.Run(
            KickMember<CommandRuntime>.Run(
                KickRequest
                    .Validate(Slash("Kick"), new KickInput(Call(), target, reason))
                    .ShouldSucceed()
            )
        );
    }

    [Fact]
    public async Task AKick_IsRanked_Dmed_Kicked_ThenRecorded_AndLogged()
    {
        var reply = await this.Kick(Member(Target, 10)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([ReadModeration, SendDm, KickCall, Insert]);
        reply.Embed.Author!.Name.ShouldBe("Kick");
        (
            Field(reply.Embed, "Sin Id"),
            Field(reply.Embed, "Moderator"),
            Field(reply.Embed, "Reason"),
            Field(reply.Embed, "Notified")
        ).ShouldBe(("**7**", "<@30>", "rude", "By DM"));
        var log = reply.Log.ShouldBeSome();
        (log.Guild, log.Type, log.At).ShouldBe((Guild, GuildLogType.Moderation, At));
        this._env.Discord.Actions.ShouldHaveSingleItem().Reason.ShouldBe(Some("rude"));
        var dm = this
            ._env.Discord.DirectMessages.ShouldHaveSingleItem()
            .Message.Embeds.ShouldHaveSingleItem();
        (dm.Author!.Name, dm.Description).ShouldBe(
            ("Kicked", "You have been kicked from **Test Server** for rude")
        );
        var parameters = this._env.Database.Calls.ShouldHaveSingleItem().Parameters!;
        (Value(parameters, "Type"), Value(parameters, "At")).ShouldBe(((int)SinType.Kick, At));
    }

    [Fact]
    public async Task ARankRefusal_KicksNobody()
    {
        (await this.Kick(Member(Target, 30))).ShouldFail().ShouldBeOfType<Forbidden>();

        this._env.Journal.Entries.ShouldBe([ReadModeration]);
    }

    /// <summary>Kick before the sin: a refused kick records nothing.</summary>
    [Fact]
    public async Task ARefusedKick_RecordsNothing()
    {
        this._env.Discord.Fails(
            "Discord.Kick",
            FakeDiscord.MissingPermission(Guild, "Kick Members")
        );

        (await this.Kick(Member(Target, 10))).ShouldFail().ShouldBeOfType<Forbidden>();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    /// <summary>The member is gone with no sin; never retried.</summary>
    [Fact]
    public async Task AnInsertFailure_AfterTheKick_Fails_WithoutARetry()
    {
        this._env.Database.Fails(
            "Sins.Insert",
            new Unavailable("The database could not be reached.")
        );

        (await this.Kick(Member(Target, 10))).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldContain(KickCall);
        this._env.Journal.Entries.Count(entry => entry == Insert).ShouldBe(1);
    }

    [Fact]
    public async Task ARefusedKick_AfterTheDm_SaysTheMemberWasMessaged()
    {
        this._env.Discord.Fails(
            "Discord.Kick",
            FakeDiscord.MissingPermission(Guild, "Kick Members")
        );

        (await this.Kick(Member(Target, 10)))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Message.ShouldEndWith(
                "\n" + ModerationErrors.AlreadySent(KickMember<CommandRuntime>.Action)
            );
        this._env.Journal.Entries.ShouldNotContain(Insert);
    }

    [Fact]
    public async Task AKick_IsNeverRetried()
    {
        this._env.Discord.Fails("Discord.Kick", FakeDiscord.Outage("Discord.Kick"));

        await this.Kick(Member(Target, 10));

        this._env.Journal.Entries.Count(entry => entry == KickCall).ShouldBe(1);
    }

    [Fact]
    public async Task ABot_IsKicked_WithoutADm()
    {
        var reply = await this.Kick(Member(Target, 10, true)).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(SendDm);
        Field(reply.Embed, "Notified").ShouldBe("No: bots can't receive DMs");
    }

    [Fact]
    public async Task NoReason_LeavesTheReasonOut()
    {
        var reply = await this.Kick(Member(Target, 10), null).ShouldSucceed();

        FieldNames(reply.Embed).ShouldNotContain("Reason");
        Value(this._env.Database.Calls.Single().Parameters!, "Reason").ShouldBeNull();
    }
}
