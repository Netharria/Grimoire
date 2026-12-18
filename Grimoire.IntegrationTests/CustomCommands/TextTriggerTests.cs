// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     The <c>!name</c> text trigger's parsing and edge cases, past what
///     <see cref="CustomCommandUseTests" /> covers.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class TextTriggerTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>A space after the <c>!</c> isn't a name: nothing runs and nothing reacts.</summary>
    [Fact]
    public async Task ASpaceAfterTheBang_DoesNotRun()
    {
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.General, "! hello");

        (await PostsAfterSettlingAsync()).ShouldBeFalse();
        this._bot.Rest.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put
                                                            && request.Path.Contains("/reactions/"));
    }

    /// <summary>Names ignore case: <c>!Hello</c> runs <c>hello</c>.</summary>
    [Fact]
    public async Task ADifferentlyCasedName_Runs()
    {
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.General, "!Hello");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldBe("Hello there!");
        (await WaitForUsesAsync(1)).ShouldBe([(Guild.User1.Id, "hello")]);
    }

    /// <summary>A newline ends the name like a space; the next line is the message.</summary>
    [Fact]
    public async Task ANewlineAfterTheName_StartsTheMessage()
    {
        await LearnAsync("say", "said: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, "!say\nmore text");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldBe("said: more text");
    }

    /// <summary>The message keeps its spacing as typed.</summary>
    [Fact]
    public async Task RepeatedSpaces_InTheMessage_AreKept()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, $"!hug {Guild.Moderator.Mention} a    b");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldEndWith("gets a hug: a    b");
        await WaitForUsesAsync(1);
    }

    /// <summary>An unknown name gets the ❓ reaction, and nothing is posted.</summary>
    [Fact]
    public async Task AnUnknownName_GetsTheQuestionMark()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "!nothing here");

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path.Contains("/reactions/"));
        (await PostsAfterSettlingAsync()).ShouldBeFalse();
    }

    /// <summary>A mention of a user Discord doesn't know isn't resolved, and stays in the message.</summary>
    [Fact]
    public async Task AnUnknownUserMention_StaysInTheMessage()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, "!hug <@1> hi");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldBe(" gets a hug: <@1> hi");
        await WaitForUsesAsync(1);
    }

    /// <summary>A reply to another message counts as a trigger.</summary>
    [Fact]
    public async Task AReplyMessage_Runs()
    {
        await LearnAsync("hello", "Hello there!");
        var earlier = this._bot.SendMessage(Guild.Moderator, Guild.General, "something");

        SendReply(Guild.User1, earlier, "!hello");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldBe("Hello there!");
        await WaitForUsesAsync(1);
    }

    /// <summary>
    ///     PluralKit reposts a proxied message through a webhook. The webhook copy has no member, and only the
    ///     original runs the command.
    /// </summary>
    [Fact]
    public async Task APluralKitProxy_RunsTheCommandOnce()
    {
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.General, "a:!hello");
        this._bot.SendMessage(Guild.User1, Guild.General, "!hello");
        this._bot.SendMessage(new FakeUser(1_100_000_000_000_006_001, "Alice", true), Guild.General, "!hello");

        await WaitForPostAsync();
        await WaitForUsesAsync(1);
        (await GeneralPostCountAfterSettlingAsync()).ShouldBe(1);
        (await UsesAsync()).Count.ShouldBe(1);
    }

    /// <summary>A name may start with <c>!</c>, and is then triggered with two.</summary>
    [Fact]
    public async Task ANameStartingWithABang_IsTriggeredWithTwo()
    {
        (await LearnAsync("!hello", "Hi!")).Description.ShouldBe("Added !hello custom command.");

        this._bot.SendMessage(Guild.User1, Guild.General, "!!hello");

        (await WaitForPostAsync())["content"]!.GetValue<string>().ShouldBe("Hi!");
        (await WaitForUsesAsync(1)).ShouldBe([(Guild.User1.Id, "!hello")]);
    }

    /// <summary>Content with <c>@everyone</c> shows the text and pings nobody.</summary>
    [Fact]
    public async Task EveryoneInTheContent_PingsNobody()
    {
        await LearnAsync("look", "@everyone look");

        this._bot.SendMessage(Guild.User1, Guild.General, "!look");

        var post = await WaitForPostAsync();
        post["content"]!.GetValue<string>().ShouldBe("@everyone look");
        ShouldPingNobody(post["allowed_mentions"]);
        await WaitForUsesAsync(1);
    }

    /// <summary>A role given as the mention fills %Mention and is pinged.</summary>
    [Fact]
    public async Task ARoleMention_FillsMention_AndPingsThatRole()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, $"!hug <@&{Guild.ModeratorRoleId}> hi");

        var post = await WaitForPostAsync();
        post["content"]!.GetValue<string>().ShouldBe($"<@&{Guild.ModeratorRoleId}> gets a hug: hi");
        post["allowed_mentions"]!["roles"]!.AsArray().Select(role => role!.ToString())
            .ShouldBe([FakeUser.Snowflake(Guild.ModeratorRoleId)]);
        await WaitForUsesAsync(1);
    }

    /// <summary>
    ///     <c>@everyone</c> typed as the message is left as typed, and pings nobody: allowed mentions never include it.
    /// </summary>
    [Fact]
    public async Task EveryoneInTheMessage_IsLeftAsTyped_AndPingsNobody()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, "!hug @everyone hi");

        var post = await WaitForPostAsync();
        post["content"]!.GetValue<string>().ShouldBe(" gets a hug: @everyone hi");
        ShouldPingNobody(post["allowed_mentions"]);
        await WaitForUsesAsync(1);
    }

    /// <summary>
    ///     Without Embed Links, Discord drops the embed and refuses the then-empty message with a 400. That is reported
    ///     like a channel the bot can't post in, not raised as an error.
    /// </summary>
    [Fact]
    public async Task AnEmbedCommand_WithoutEmbedLinks_IsReported_NotRaised()
    {
        await LearnAsync("rules", "Be nice", SlashOption.Boolean("embed", true));
        this._bot.Rest.On(HttpMethod.Post, $"channels/{Guild.General.Id}/messages",
            _ => FakeDiscordRest.Error(HttpStatusCode.BadRequest, 50006, "Cannot send an empty message"));

        this._bot.SendMessage(Guild.User1, Guild.General, "!rules");

        await WaitForPostAsync();
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.StartsWith(
            $"I could not post an embed custom command in {Guild.General.Mention}.", StringComparison.Ordinal) == true);
        await this._bot.SettleAsync();
        this._bot.Logs.Errors.ShouldBeEmpty();
        (await UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>
    ///     Learn refuses a custom command named like one of the bot's own commands, which run as text commands with the
    ///     same <c>!</c> prefix.
    /// </summary>
    [Theory]
    [InlineData("leaderboard")]
    [InlineData("commands")]
    [InlineData("ban")]
    public async Task Learn_OfABuiltInCommandName_IsRefused(string name)
    {
        var reply = await LearnAsync(name, "custom");

        reply.Description.ShouldBe(
            $"`{name}` is the name of one of Grimoire's own commands, so a custom command can't use it.");
        reply.IsEphemeral.ShouldBeTrue();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.CustomCommands.CountAsync(Token)).ShouldBe(0);
    }

    /// <summary>
    ///     A custom command stored under a bot command's name doesn't answer.
    ///     <c>!leaderboard</c> runs <c>/Leaderboard</c> as a text command, with Top as its default option, and only that
    ///     replies.
    /// </summary>
    [Fact]
    public async Task ACustomCommandSavedUnderABuiltInName_DoesNotAnswer_TheBotCommandDoes()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await using (var seed = database.CreateDbContext())
        {
            seed.CustomCommands.Add(TextCustomCommand.Create(CustomCommandName.Create("leaderboard").ShouldSucceed(),
                new GuildId(Guild.Id), CustomCommandContent.Create("custom board").ShouldSucceed(), [], [],
                new ModeratorId(Guild.Admin.Id), DateTimeOffset.UtcNow));
            await seed.SaveChangesAsync(Token);
        }

        this._bot.SendMessage(Guild.Moderator, Guild.General, "!leaderboard");

        var post = await WaitForPostAsync();
        post["content"]?.GetValue<string>().ShouldNotBe("custom board");
        post["embeds"].ShouldNotBeNull().AsArray().ShouldNotBeEmpty();
        (await GeneralPostCountAfterSettlingAsync()).ShouldBe(1);
        (await UsesAsync()).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     The custom command settings that take only a name (Stats, History, Forget) also run as text commands. Learn
    ///     and Revert are slash-only.
    /// </summary>
    [Fact]
    public async Task StatsHistoryAndForget_RunAsTextCommands()
    {
        await LearnAsync("hello", "hi");

        this._bot.SendMessage(Guild.Admin, Guild.General, "!commands stats hello");
        (await WaitForPostAsync())["embeds"]![0]!["author"]!["name"]!.GetValue<string>().ShouldBe("Stats for !hello");

        this._bot.SendMessage(Guild.Admin, Guild.General, "!commands history hello");
        await this._bot.Rest.WaitForRequestAsync(request => IsGeneralPost(request)
                                                            && request.Json?["embeds"]?[0]?.ToJsonString()
                                                                .Contains("Version history for hello",
                                                                    StringComparison.Ordinal) == true);

        this._bot.SendMessage(Guild.Admin, Guild.General, "!commands forget hello");
        await this._bot.Rest.WaitForRequestAsync(request => IsGeneralPost(request)
                                                            && request.Json?["embeds"]?[0]?["description"]
                                                                ?.GetValue<string>() == "Removed command hello");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.CustomCommands.CountAsync(Token)).ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private static void ShouldPingNobody(JsonNode? allowedMentions)
    {
        allowedMentions.ShouldNotBeNull();
        (allowedMentions["parse"]?.AsArray().Select(kind => kind!.GetValue<string>()) ?? []).ShouldBeEmpty();
        (allowedMentions["users"]?.AsArray() ?? []).ShouldBeEmpty();
        (allowedMentions["roles"]?.AsArray() ?? []).ShouldBeEmpty();
    }

    /// <summary>A reply (message type 19) to <paramref name="repliedTo" />, as Discord sends it.</summary>
    private void SendReply(FakeUser author, ulong repliedTo, string content)
    {
        var channel = Guild.General;
        this._bot.Gateway.Dispatch("MESSAGE_CREATE",
            new JsonObject
            {
                ["id"] = FakeUser.Snowflake(this._bot.NextSnowflake()),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["guild_id"] = FakeUser.Snowflake(Guild.Id),
                ["author"] = author.ToJson(),
                ["member"] = FakeGuild.MemberJson(Guild.GetMember(author), false),
                ["content"] = content,
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
                ["edited_timestamp"] = null,
                ["tts"] = false,
                ["mention_everyone"] = false,
                ["mentions"] = new JsonArray(),
                ["mention_roles"] = new JsonArray(),
                ["attachments"] = new JsonArray(),
                ["embeds"] = new JsonArray(),
                ["components"] = new JsonArray(),
                ["pinned"] = false,
                ["type"] = 19,
                ["flags"] = 0,
                ["message_reference"] = new JsonObject
                {
                    ["type"] = 0,
                    ["message_id"] = FakeUser.Snowflake(repliedTo),
                    ["channel_id"] = FakeUser.Snowflake(channel.Id),
                    ["guild_id"] = FakeUser.Snowflake(Guild.Id)
                }
            });
    }

    private Task<FakeReply> LearnAsync(string name, string content, params SlashOption[] options)
        => this._bot.RunSlashCommandAndWaitAsync("commands", Guild.Admin, SlashOption.Subcommand("learn",
            [SlashOption.String("name", name), SlashOption.String("content", content), .. options]));

    private bool IsGeneralPost(RecordedRequest request)
        => request.Method == HttpMethod.Post && request.Path == $"channels/{Guild.General.Id}/messages";

    private async Task<JsonNode> WaitForPostAsync()
        => (await this._bot.Rest.WaitForRequestAsync(IsGeneralPost)).Json!;

    /// <summary>How many posts the bot made in #general, once it has settled.</summary>
    private Task<int> GeneralPostCountAfterSettlingAsync()
        => this._bot.AfterSettlingAsync(() => Task.FromResult(this._bot.Rest.Requests.Count(IsGeneralPost)));

    private Task<bool> PostsAfterSettlingAsync()
        => this._bot.SentAfterSettlingAsync(IsGeneralPost);

    private Task<List<(ulong, string)>> WaitForUsesAsync(int count)
        => GrimoireTestBot.EventuallyAsync(UsesAsync, uses => uses.Count >= count);

    private async Task<List<(ulong, string)>> UsesAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return
        [
            .. (await dbContext.CustomCommandUsages.ToListAsync(Token)).Select(use =>
                (use.UserId.Value, use.Name.Value))
        ];
    }
}
