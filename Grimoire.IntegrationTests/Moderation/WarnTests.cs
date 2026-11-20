// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Warn</c> through the real host (spec 3.2, section 8): the smoke test (C7), the registration, DSharpPlus's
///     permission check, and the text command. The rules (self, blank reason, bots, non-members, closed DMs, the
///     embeds) are unit tests in <c>Grimoire.UnitTests/Features/Moderation/Warn</c>; the module gate is covered for
///     every command by <c>CommandMatrixTests</c> and <c>ModuleGateTests</c>.
/// </summary>
[Collection("Test collection")]
public sealed class WarnTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private FakeGuild Guild => this._bot.Guild;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    ///     MOD-57, end to end: the defer, the DM before the reply (Q3b), the reply, the sin, and the same embed in the
    ///     mod log with the DM's outcome.
    /// </summary>
    [Fact]
    public async Task Warn_DefersThenDmsThenReplies_RecordsTheSin_AndPostsToTheModLog()
    {
        var interaction = this._bot.RunSlashCommand("Warn", this.Guild.Moderator,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.String("reason", "be nice"));

        var callback = await this._bot.Rest.WaitForRequestAsync(interaction.IsCallback);
        callback.Json!["type"]!.GetValue<int>().ShouldBe(5, "Warn defers before touching the database");

        var reply = await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit);
        var embed = reply.Json!["embeds"]![0]!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Warn");
        Field(embed, "User").ShouldBe(this.Guild.User1.Mention);
        Field(embed, "Moderator").ShouldBe(this.Guild.Moderator.Mention);
        Field(embed, "Reason").ShouldBe("be nice");
        Field(embed, "Notified").ShouldBe("By DM");

        var requests = this._bot.Rest.Requests.ToList();
        var dmChannel = requests.FindIndex(request =>
            request.Method == HttpMethod.Post && request.Path == "users/@me/channels");
        dmChannel.ShouldBeGreaterThanOrEqualTo(0, "the member is DMed");
        requests[dmChannel].Json!["recipient_id"]!.ToString().ShouldBe(FakeUser.Snowflake(this.Guild.User1.Id));
        var dm = requests.FindIndex(dmChannel, request => request.Method == HttpMethod.Post
                                                          && request.Path.StartsWith("channels/", StringComparison.Ordinal)
                                                          && !this._bot.IsModLogPost(request));
        requests[dm].Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe($"You have been warned in **{this.Guild.Name}** by {this.Guild.Moderator.Mention} for be nice");
        dm.ShouldBeLessThan(requests.FindIndex(interaction.IsOriginalResponseEdit), "the DM goes before the reply (Q3b)");

        await using var dbContext = database.CreateDbContext();
        var sin = await dbContext.Sins.Include(s => s.ReasonHistory).SingleAsync(Token);
        sin.SinType.ShouldBe(SinType.Warn);
        sin.UserId.ShouldBe(new UserId(this.Guild.User1.Id));
        sin.GuildId.ShouldBe(new GuildId(this.Guild.Id));
        sin.Actor.ShouldBe(new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id)));
        sin.ReasonHistory.ShouldHaveSingleItem().Reason.Value.ShouldBe("be nice");
        Field(embed, "Sin Id").ShouldBe($"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**");

        var logged = await this._bot.WaitForModLogEmbedAsync(posted =>
            posted["author"]?["name"]?.GetValue<string>() == "Warn");
        Field(logged, "Notified").ShouldBe("By DM");
        Field(logged, "Sin Id").ShouldBe(Field(embed, "Sin Id"));

        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     For slash commands DSharpPlus only checks the bot's own permissions; the ManageMessages gate on the
    ///     user is enforced by Discord from the registered default member permissions. This pins that registration.
    /// </summary>
    [Fact]
    public void Warn_IsRegisteredSoOnlyManageMessagesCanSeeIt()
    {
        var registered = this._bot.Rest.RegisteredCommands["warn"];

        registered["default_member_permissions"]!.ToString()
            .ShouldBe(FakeGuild.ManageMessagesPermission.ToString(CultureInfo.InvariantCulture));
        registered["options"]!.AsArray().Select(option => option!["name"]!.GetValue<string>())
            .ShouldBe(["user", "reason"]);
    }

    /// <summary>MOD-61 and MOD-62: Discord's client enforces the reason's length and presence.</summary>
    [Fact]
    public void Warn_ReasonIsRegisteredAsRequired_AndAtMostOneThousandCharacters()
    {
        var reason = this._bot.Rest.RegisteredCommands["warn"]["options"]!.AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "reason")!;

        reason["required"]!.GetValue<bool>().ShouldBeTrue();
        reason["max_length"]!.GetValue<int>().ShouldBe(1000);
    }

    /// <summary>
    ///     MOD-65: DSharpPlus's permission check lets the owner and an administrator through without the role. The other
    ///     pairs (a moderator warning an admin or a bot, MOD-66) are a unit theory, since only self is refused.
    /// </summary>
    [Theory]
    [InlineData("owner")]
    [InlineData("admin")]
    public async Task Warn_ByTheOwnerOrAnAdmin_IsAllowed(string moderatorName)
    {
        var moderator = moderatorName == "owner" ? this.Guild.Owner : this.Guild.Admin;

        var reply = await this._bot.RunSlashCommandAndWaitAsync("Warn", moderator,
            SlashOption.User("user", this.Guild.User1), SlashOption.String("reason", "x"));

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Warn");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.SingleAsync(Token)).Actor
            .ShouldBe(new ModerationActor.Moderator(new ModeratorId(moderator.Id)));
    }

    /// <summary>C11 and UX 3: a text warn replies publicly, and the reason is the whole rest of the message.</summary>
    [Fact]
    public async Task Warn_AsText_RepliesPublicly_WithTheWholeReason()
    {
        this._bot.SendMessageMentioning(this.Guild.Moderator, this.Guild.General,
            $"!warn {this.Guild.User1.Mention} be nice to everyone", this.Guild.User1);

        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{this.Guild.General.Id}/messages"
                                              && request.Json?["embeds"]?[0]?["author"]?["name"] is not null);
        var embed = post.Json!["embeds"]![0]!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Warn", post.Body);
        Field(embed, "Reason").ShouldBe("be nice to everyone");

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.Include(s => s.ReasonHistory).SingleAsync(Token)).ReasonHistory
            .ShouldHaveSingleItem().Reason.Value.ShouldBe("be nice to everyone");
    }

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray()
            .Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!.GetValue<string>();
}
