// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using DSharpPlus.Entities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Shared.Discord;

/// <summary>
///     The live Discord edge against the fake REST: what each failure becomes, and which calls
///     are retried. The fake answers like Discord, so the exceptions are DSharpPlus's own.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class LiveDiscordTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);
    private ChannelId General => new(Guild.General.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task<Fin<A>> Run<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await effect.RunAsync(
            new GrimoireRuntime(this._bot.Services.GetRequiredService<GrimoireEnv>()),
            linked.Env
        );
    }

    private int Requests(HttpMethod method, string path) =>
        this._bot.Rest.Requests.Count(request => request.Method == method && request.Path == path);

    private MessageId SeedMessage() =>
        new(
            this._bot.Rest.SeedHistory(
                Guild.General,
                (Guild.User1, DateTimeOffset.UtcNow.AddMinutes(-1))
            )[0]
        );

    [Fact]
    public async Task AMember_IsCopiedIntoASnapshot()
    {
        var member = (
            await Run(Discord<GrimoireRuntime>.GetMember(GuildId, new UserId(Guild.User1.Id)))
        ).ShouldSucceed();

        member.Guild.ShouldBe(GuildId);
        member.User.Id.ShouldBe(new UserId(Guild.User1.Id));
        member.User.Username.Value.ShouldBe("user1");
        member.DisplayName.ShouldBe("user1");
        member.AvatarUrl.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task AnUnknownMember_IsNotFound() =>
        (
            await Run(
                Discord<GrimoireRuntime>.GetMember(GuildId, new UserId(1_100_000_000_000_000_999))
            )
        )
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("That member no longer exists.");

    [Fact]
    public async Task AGuildTheBotIsntIn_IsNotFound_WithNoRefusal() =>
        (
            await Run(
                Discord<GrimoireRuntime>.GetMember(
                    new GuildId(1_100_000_000_000_009_999),
                    new UserId(Guild.User1.Id)
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("The server is no longer available to me.");

    [Fact]
    public async Task AGuildsInvites_AreCopiedIntoSnapshots()
    {
        Guild.Invites.AddRange([
            new FakeInvite("once", Guild.Admin, 0, 1),
            new FakeInvite("open", null, 4),
        ]);

        var listing = (await Run(Discord<GrimoireRuntime>.GetInvites(GuildId))).ShouldSucceed();

        listing
            .Invites.Map(invite =>
                (
                    invite.Code.Value,
                    invite.Url.Value,
                    invite.Inviter.Map(name => name.Value),
                    invite.Uses,
                    invite.Limit,
                    invite.Expiry
                )
            )
            .ShouldBe([
                (
                    "once",
                    "https://discord.gg/once",
                    Some("admin"),
                    0,
                    new InviteLimit.UpTo(1),
                    new InviteExpiry.Never()
                ),
                (
                    "open",
                    "https://discord.gg/open",
                    Option<string>.None,
                    4,
                    new InviteLimit.Unlimited(),
                    new InviteExpiry.Never()
                ),
            ]);
    }

    [Fact]
    public async Task InvitesWithoutManageServer_AreForbidden_WithoutARequest()
    {
        Guild.BotPermissions = FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission;
        this._bot.Gateway.Dispatch(
            "GUILD_ROLE_UPDATE",
            new JsonObject
            {
                ["guild_id"] = FakeUser.Snowflake(Guild.Id),
                ["role"] = Guild.RoleJsonOf(Guild.BotRoleId),
            }
        );
        await this._bot.SettleAsync();
        var before = Requests(HttpMethod.Get, $"guilds/{Guild.Id}/invites");

        (await Run(Discord<GrimoireRuntime>.GetInvites(GuildId)))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Refusal.Map(refusal => refusal.Permission)
            .ShouldBe(Some("Manage Server"));
        Requests(HttpMethod.Get, $"guilds/{Guild.Id}/invites").ShouldBe(before);
    }

    [Fact]
    public async Task InvitesOfAGuildTheBotIsntIn_AreNotFound() =>
        (await Run(Discord<GrimoireRuntime>.GetInvites(new GuildId(1_100_000_000_000_009_999))))
            .ShouldFail()
            .ShouldBeOfType<NotFound>();

    [Fact]
    public async Task AChannel_IsCopiedIntoASnapshot()
    {
        var channel = (await Run(Discord<GrimoireRuntime>.GetChannel(General))).ShouldSucceed();

        (channel.Id, channel.Guild, channel.Name).ShouldBe((General, Some(GuildId), "general"));
    }

    [Fact]
    public async Task AMessage_IsCopiedIntoASnapshot()
    {
        var id = SeedMessage();

        var message = (await Run(Discord<GrimoireRuntime>.GetMessage(General, id))).ShouldSucceed();

        (message.Id, message.Channel, message.Author, message.Content).ShouldBe(
            (id, General, new UserId(Guild.User1.Id), "seeded")
        );
    }

    [Fact]
    public async Task ALookupThatGetsAServerError_IsRetried_AndSucceeds()
    {
        var id = SeedMessage();
        var path = $"channels/{Guild.General.Id}/messages/{id.Value}";
        this._bot.Rest.FailOnce(
            HttpMethod.Get,
            path,
            FakeDiscordRest.Error(HttpStatusCode.InternalServerError, 0, "Internal Server Error")
        );

        (await Run(Discord<GrimoireRuntime>.GetMessage(General, id))).ShouldSucceed();

        Requests(HttpMethod.Get, path).ShouldBe(2);
    }

    [Fact]
    public async Task ALookupRefusedForAPermission_IsForbidden_WithTheRefusal()
    {
        var id = SeedMessage();
        this._bot.Rest.FailOnce(
            HttpMethod.Get,
            $"channels/{Guild.General.Id}/messages/{id.Value}",
            FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
        );

        var error = (await Run(Discord<GrimoireRuntime>.GetMessage(General, id)))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        error.Refusal.ShouldBe(
            new BotRefusal(GuildId, General, "Read Message History", "look up that message")
        );
    }

    [Fact]
    public async Task Unauthorized_IsADefect()
    {
        var id = SeedMessage();
        this._bot.Rest.FailOnce(
            HttpMethod.Get,
            $"channels/{Guild.General.Id}/messages/{id.Value}",
            FakeDiscordRest.Error(HttpStatusCode.Unauthorized, 0, "401: Unauthorized")
        );

        var error = (await Run(Discord<GrimoireRuntime>.GetMessage(General, id))).ShouldFail();

        error.ShouldNotBeAssignableTo<Expected>();
        error.Message.ShouldContain("401", customMessage: error.ToString());
    }

    [Fact]
    public async Task ASentMessage_ReturnsItsId()
    {
        var id = (
            await Run(
                Discord<GrimoireRuntime>.SendMessage(
                    General,
                    new DiscordMessageBuilder().WithContent("hello")
                )
            )
        ).ShouldSucceed();

        this._bot.Rest.PostsIn(Guild.General)
            .ShouldContain(post => post["id"]!.ToString() == id.Value.ToString());
    }

    [Fact]
    public async Task ASendThatGetsABadGateway_IsUnavailable_AndPostedOnce()
    {
        var path = $"channels/{Guild.General.Id}/messages";
        this._bot.Rest.FailOnce(
            HttpMethod.Post,
            path,
            FakeDiscordRest.Error(HttpStatusCode.BadGateway, 0, "502: Bad Gateway")
        );

        (
            await Run(
                Discord<GrimoireRuntime>.SendMessage(
                    General,
                    new DiscordMessageBuilder().WithContent("once")
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        Requests(HttpMethod.Post, path).ShouldBe(1);
    }

    [Fact]
    public async Task ASendRefusedForAPermission_NamesTheChannel_AndCarriesTheRefusal()
    {
        this._bot.Rest.FailOnce(
            HttpMethod.Post,
            $"channels/{Guild.General.Id}/messages",
            FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
        );

        var error = (
            await Run(
                Discord<GrimoireRuntime>.SendMessage(
                    General,
                    new DiscordMessageBuilder().WithContent("x")
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        error.Message.ShouldBe(
            $"I don't have permission to send a message in <#{Guild.General.Id}>. I need **Send Messages**."
        );
        error.Refusal.Case.ShouldBeOfType<BotRefusal>().Channel.ShouldBe(Some(General));
    }

    [Fact]
    public async Task ADirectMessageToClosedDms_IsForbidden_WithNoRefusal()
    {
        this._bot.Rest.FailOnce(
            HttpMethod.Post,
            $"channels/{Guild.User1.Id + 1_000}/messages",
            FakeDiscordRest.Error(
                HttpStatusCode.Forbidden,
                50007,
                "Cannot send messages to this user"
            )
        );

        var error = (
            await Run(
                Discord<GrimoireRuntime>.SendDirectMessage(
                    new UserId(Guild.User1.Id),
                    new DiscordMessageBuilder().WithContent("hi")
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        error.Message.ShouldBe("The member doesn't accept direct messages from me.");
        error.Refusal.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task DeletingAMessage_RemovesIt()
    {
        var id = SeedMessage();

        (await Run(Discord<GrimoireRuntime>.DeleteMessage(General, id, "test"))).ShouldSucceed();

        this._bot.Rest.HistoryIds(Guild.General).ShouldNotContain(id.Value);
    }

    [Fact]
    public async Task DeletingAMessageThatsAlreadyGone_Succeeds() =>
        (
            await Run(
                Discord<GrimoireRuntime>.DeleteMessage(
                    General,
                    new MessageId(1_100_000_000_000_777_777),
                    "test"
                )
            )
        ).ShouldSucceed();
}
