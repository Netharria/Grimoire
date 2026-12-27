// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

/// <summary>/Mutes Set's checks and wording, and /Mutes View's lines.</summary>
public sealed class MuteAdminTests
{
    private static readonly RoleId _muted = new(60);
    private static readonly UserId _member = new(40);

    private static readonly long _ends = At.AddHours(1).ToUnixTimeSeconds();

    private readonly TestEnv _env = new();

    public MuteAdminTests()
    {
        Seed(this._env.Discord);
    }

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("Mutes Set"), Call()).ShouldSucceed();

    private static RoleSnapshot Role(RoleId id, int position = 10, bool managed = false) =>
        new(id, Guild, "Muted", position, DiscordPermissions.None, managed);

    /// <summary>The moderator at 20, with Manage Roles.</summary>
    private static MemberSnapshot RoleManager =>
        TheModerator with
        {
            Permissions = new DiscordPermissions(DiscordPermission.ManageRoles),
        };

    private static Validation<Error, SetMuteRoleRequest> Validate(
        RoleSnapshot role,
        MemberSnapshot? invoker = null
    ) =>
        SetMuteRoleRequest.Validate(
            Slash("Mutes Set"),
            new SetMuteRoleInput(Call(invoker ?? RoleManager), role)
        );

    private Task<Fin<Reply>> Set(RoleSnapshot role) =>
        this._env.Run(SetMuteRole<GrimoireRuntime>.Run(Validate(role).ShouldSucceed()));

    [Fact]
    public void AnInvokerWithoutManageRoles_IsRefused() =>
        Validate(Role(_muted), TheModerator)
            .ShouldFail()
            .Message.ShouldBe(
                $"You need **Manage Roles** to choose a role I give out, such as <@&{_muted}>."
            );

    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void ARoleAtOrAboveTheInvoker_IsRefused(int position) =>
        Validate(Role(_muted, position))
            .ShouldFail()
            .Message.ShouldBe(
                $"<@&{_muted}> is at or above your highest role, so you can't choose it."
            );

    [Fact]
    public void ARoleAboveTheInvokerAndTheBot_GivesBothRefusals() =>
        Validate(Role(_muted, 50))
            .ShouldFail()
            .AsIterable()
            .Map(error => error.Message)
            .ToSeq()
            .ShouldBe([
                $"<@&{_muted}> is at or above your highest role, so you can't choose it.",
                $"<@&{_muted}> is at or above my highest role, so I couldn't give it to anyone.",
            ]);

    [Fact]
    public void TheOwner_MaySetARoleAboveTheirRoles() =>
        Validate(Role(_muted, 49), TheOwner).IsSuccess.ShouldBeTrue();

    [Fact]
    public void Everyone_IsRefused() =>
        MuteRoleCheck
            .Of(Role(new RoleId(Guild.Value)), TheCall)
            .ShouldFail()
            .Message.ShouldBe("@everyone can't be the mute role.");

    [Fact]
    public void AManagedRole_IsRefused() =>
        MuteRoleCheck
            .Of(Role(_muted, managed: true), TheCall)
            .ShouldFail()
            .Message.ShouldBe("A role managed by an integration can't be the mute role.");

    [Theory]
    [InlineData(50)]
    [InlineData(51)]
    public void ARoleAtOrAboveTheBot_IsRefused(int position) =>
        MuteRoleCheck
            .Of(Role(_muted, position), TheCall)
            .ShouldFail()
            .Message.ShouldBe(
                $"<@&{_muted}> is at or above my highest role, so I couldn't give it to anyone."
            );

    [Fact]
    public void ARoleBelowTheBot_IsAccepted() =>
        MuteRoleCheck.Of(Role(_muted, 49), TheCall).IsSuccess.ShouldBeTrue();

    [Fact]
    public async Task ANewRole_IsStored_Logged_AndPointsAtDiagnostics()
    {
        var reply = await this.Set(Role(_muted)).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            $"Will now use <@&{_muted}> for muting members. Run `/Diagnostics Fix` so it's denied in every channel."
        );
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> set the mute role to <@&{_muted}>."));
        this._env.Settings.Versions<ModerationConfig>(Guild)
            .Single()
            .Document.MuteRole.ShouldBe(_muted);
    }

    [Fact]
    public async Task TheRoleItIsAlready_SaysSo_InYellow_AndIsNotLogged()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = _muted });

        var reply = await this.Set(Role(_muted)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@&{_muted}> is already the mute role.");
        reply.Embed.Color?.Value.ShouldBe(GrimoireColor.Yellow.Value);
        reply.Log.IsNone.ShouldBeTrue();
    }

    private static MuteListing Listing(
        bool pending,
        bool inServer,
        string? display = "Ann",
        string? user = "ann"
    ) => new(_member, At.AddHours(1), pending, Optional(display), Optional(user), inServer);

    [Fact]
    public void AnAppliedMute_IsTheNameAndMention_AndTheEnd() =>
        ViewMutes.Line(Listing(false, true)).ShouldBe($"Ann (ann) <@40> · ends <t:{_ends}:R>");

    [Fact]
    public void AQueuedMute_SaysSo() =>
        ViewMutes.Line(Listing(true, true)).ShouldEndWith(" (queued)");

    [Fact]
    public void AWaitingMute_SaysItWaitsForARejoin() =>
        ViewMutes.Line(Listing(true, false)).ShouldEndWith(" (waiting for them to rejoin)");

    [Fact]
    public void AnActiveMuteOfSomeoneWhoLeft_SaysTheyLeft() =>
        ViewMutes.Line(Listing(false, false)).ShouldEndWith(" (left the server)");

    [Fact]
    public void AMemberWithNoStoredName_IsTheMentionOnce() =>
        ViewMutes.Line(Listing(false, true, null, null)).ShouldBe($"<@40> · ends <t:{_ends}:R>");

    [Fact]
    public async Task TheView_ListsMutesInForce_WithWhoIsHere()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = _muted });
        this._env.Discord.Has(Role(_muted)).Has(Member(_member, 0));
        this._env.Database.Returns(
            MuteSql.InForceInName,
            new MuteSql.Listed(_member, At.AddHours(1), "Active", "Ann", "ann"),
            new MuteSql.Listed(new UserId(41), At.AddHours(2), "Pending", null, null)
        );

        var reply = await this._env.Run(ViewMutes<GrimoireRuntime>.Run(TheCall)).ShouldSucceed();

        var text = reply.Embed.Description ?? "";
        text.ShouldContain($"**Mute role:** <@&{_muted}>");
        text.ShouldContain($"Ann (ann) <@40> · ends <t:{_ends}:R>\n");
        text.ShouldContain("<@41> · ends");
        text.ShouldContain("(waiting for them to rejoin)");
    }

    [Fact]
    public async Task TheView_WithNoMutes_SaysNone_AndADeletedRole()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = _muted });
        this._env.Database.Returns<MuteSql.Listed>(MuteSql.InForceInName);

        var reply = await this._env.Run(ViewMutes<GrimoireRuntime>.Run(TheCall)).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            $"**Mute role:** deleted role (`{_muted}`)\n\n**Muted members**\nNone"
        );
    }
}
