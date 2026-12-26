// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text;
using Grimoire.Features.Leveling.Awards;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     The text forms of <c>/Leaderboard</c> and <c>/Reclaim</c>, and the username backfill that names ranked users the
///     bot never recorded.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class LeaderboardTextAndBackfillTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const ulong Gone = 1_100_000_000_000_008_001;
    private const ulong Deleted = 1_100_000_000_000_008_002;
    private const ulong Unknown = 1_100_000_000_000_008_003;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync()
    {
        await this._bot.DisposeAsync();
        await database.ResetDatabase();
        await this.RefreshAsync();
    }

    [Fact]
    public async Task Leaderboard_AsText_ShowsTheTop_WithNames()
    {
        await this.SeedXpAsync((this.Guild.User1, 10), (this.Guild.Admin, 20));

        var description = await this.TextReplyAsync(this.Guild.Moderator, "!leaderboard");

        description.ShouldBe(
            $"**1** {this.Guild.Admin.Username} **XP:** 20\n**2** {this.Guild.User1.Username} **XP:** 10"
        );
    }

    [Fact]
    public async Task Leaderboard_AsText_Me_CentresOnTheInvoker()
    {
        await this.SeedXpAsync((this.Guild.Moderator, 10));

        (await this.TextReplyAsync(this.Guild.Moderator, "!leaderboard me")).ShouldBe(
            $"**1** {this.Guild.Moderator.Username} **XP:** 10"
        );
    }

    [Fact]
    public async Task Leaderboard_AsText_AUser_CentresOnThem()
    {
        await this.SeedXpAsync((this.Guild.User1, 10));

        (
            await this.TextReplyAsync(
                this.Guild.Moderator,
                $"!leaderboard {this.Guild.User1.Mention}",
                this.Guild.User1
            )
        ).ShouldBe($"**1** {this.Guild.User1.Username} **XP:** 10");
    }

    [Fact]
    public async Task Leaderboard_AsText_WithAnUnreadableWord_SaysHowToUseIt() =>
        (await this.TextReplyAsync(this.Guild.Moderator, "!leaderboard top")).ShouldBe(
            LeaderboardRequest.Unreadable
        );

    /// <summary>A member's text leaderboard outside the user-command channel only reacts 🔒.</summary>
    [Fact]
    public async Task Leaderboard_AsText_ByAMember_OutsideTheUserCommandChannel_ReactsWithALock()
    {
        var messageId = this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!leaderboard");

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"channels/{this.Guild.General.Id}/messages/{messageId}/reactions/🔒/@me"
        );
    }

    [Theory]
    [InlineData("all", 50, 0)]
    [InlineData("ALL", 50, 0)]
    [InlineData("20", 20, 30)]
    [InlineData("80", 50, 0)]
    public async Task Reclaim_AsText_TakesAllOrAnAmount(string word, int taken, int left)
    {
        await this.SeedXpAsync(false, (this.Guild.User1, 50));

        (
            await this.TextReplyAsync(
                this.Guild.Moderator,
                $"!reclaim {this.Guild.User1.Mention} {word}",
                this.Guild.User1
            )
        ).ShouldBe($"{taken} xp has been taken from {this.Guild.User1.Mention}.");
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(left);
    }

    [Theory]
    [InlineData("some")]
    [InlineData("0")]
    public async Task Reclaim_AsText_WithoutAllOrAnAmount_IsRefused(string word)
    {
        await this.SeedXpAsync(false, (this.Guild.User1, 50));

        (
            await this.TextReplyAsync(
                this.Guild.Moderator,
                $"!reclaim {this.Guild.User1.Mention} {word}",
                this.Guild.User1
            )
        ).ShouldBe(word == "0" ? ReclaimRequest.AmountMissing : ReclaimRequest.Unreadable);
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(50);
    }

    /// <summary>
    ///     Ranked users the bot never recorded: one Discord knows, one deleted account, and one id Discord doesn't know.
    ///     After the backfill the first two are named, the last stays a mention, and a second run asks nothing.
    /// </summary>
    [Fact]
    public async Task Backfill_NamesRankedUsers_OnceEach()
    {
        await this.SeedXpAsync(
            (new FakeUser(Gone, "gone"), 30),
            (new FakeUser(Deleted, "x"), 20),
            (new FakeUser(Unknown, "y"), 10)
        );
        this._bot.Rest.On(HttpMethod.Get, @"^users/\d+$", request =>
            ulong.Parse(request.Path.Split('/')[1]) switch
            {
                Gone => UserJson(new FakeUser(Gone, "gone")),
                Deleted => UserJson(new FakeUser(Deleted, "deleted_user_5a1b")),
                _ => FakeDiscordRest.Error(HttpStatusCode.NotFound, 10013, "Unknown User"),
            }
        );

        await this._bot.RunEffectTickAsync<UsernameBackfill>();

        (await this.TextReplyAsync(this.Guild.Moderator, "!leaderboard")).ShouldBe(
            string.Join(
                '\n',
                "**1** gone **XP:** 30",
                "**2** Deleted User **XP:** 20",
                $"**3** <@{Unknown}> **XP:** 10"
            )
        );
        var asked = this._bot.Rest.Requests.Count(request =>
            request.Path.StartsWith("users/11", StringComparison.Ordinal)
        );
        await this._bot.RunEffectTickAsync<UsernameBackfill>();
        this._bot.Rest.Requests.Count(request =>
                request.Path.StartsWith("users/11", StringComparison.Ordinal)
            )
            .ShouldBe(asked);
    }

    /// <summary>
    ///     The slash registrations are what they were before the text forms: option names, types (4 integer, 6 user),
    ///     whether each is required, and the choices.
    /// </summary>
    [Theory]
    [InlineData("leaderboard", "option:4:False:Top=0,Me=1,User=2|user:6:False:")]
    [InlineData(
        "reclaim",
        "user:6:True:|option:4:True:Take all their xp.=0,Take a specific amount.=1|amount:4:False:"
    )]
    [InlineData("award", "user:6:True:|xp:4:True:")]
    [InlineData("level", "user:6:False:")]
    public void TheSlashOptions_AreUnchanged(string command, string expected) =>
        string.Join(
                '|',
                this._bot.Rest.RegisteredCommands[command]["options"]!
                    .AsArray()
                    .Select(option =>
                        $"{option!["name"]}:{option["type"]}:{option["required"]?.GetValue<bool>() ?? false}:"
                        + string.Join(
                            ',',
                            option["choices"]
                                ?.AsArray()
                                .Select(choice => $"{choice!["name"]}={choice["value"]}")
                                ?? []
                        )
                    )
            )
            .ShouldBe(expected);

    private static HttpResponseMessage UserJson(FakeUser user) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                user.ToJson().ToJsonString(),
                Encoding.UTF8,
                "application/json"
            ),
        };

    /// <summary>Sends a text command in #general and returns the description of the embed the bot posts there.</summary>
    private async Task<string> TextReplyAsync(
        FakeUser author,
        string text,
        params FakeUser[] mentioned
    )
    {
        if (mentioned.Length == 0)
            this._bot.SendMessage(author, this.Guild.General, text);
        else
            this._bot.SendMessageMentioning(author, this.Guild.General, text, mentioned);

        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0]?["description"] is not null
        );
        return post.Json!["embeds"]![0]!["description"]!.GetValue<string>();
    }

    private Task SeedXpAsync(params (FakeUser User, int Xp)[] entries) =>
        this.SeedXpAsync(true, entries);

    private async Task SeedXpAsync(bool refresh, params (FakeUser User, int Xp)[] entries)
    {
        foreach (var entry in entries)
            await database.Rows.EarnAsync(this.GuildId, new UserId(entry.User.Id), entry.Xp);

        if (refresh)
            await this.RefreshAsync();
    }

    private Task RefreshAsync() => database.Rows.RefreshLeaderboardAsync();

    private async Task<long> XpOfAsync(FakeUser user) =>
        await database.Rows.TotalAsync(this.GuildId, new UserId(user.Id));
}
