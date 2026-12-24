// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     Using custom commands: <c>/Command</c>, and <c>!name</c> text triggers through
///     <c>MESSAGE_CREATE</c>. Commands are learned through <c>/Commands Learn</c>. <c>%Mention</c> and
///     <c>%Message</c> are filled from the options or the words after the name, and every use is recorded.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CustomCommandUseTests(GrimoireCoreFactory database) : IAsyncLifetime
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

    [Fact]
    public async Task SlashCommand_RepliesWithTheContent_AndRecordsTheUse()
    {
        await this.LearnAsync("hello", "Hello there!");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );

        reply.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        (await this.WaitForUsesAsync(1)).ShouldBe([(this.Guild.User1.Id, "hello")]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>In a thread locked against the member, the reply is private; outside it, public.</summary>
    [Fact]
    public async Task SlashCommand_InALockedThread_RepliesPrivately()
    {
        await this.LearnAsync("hello", "Hello there!");
        await this._bot.LockThreadAsync(this.Guild.PublicThread, TimeSpan.FromMinutes(5));

        var locked = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.PublicThread,
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );
        var open = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.General,
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );

        locked.IsEphemeral.ShouldBeTrue();
        locked.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        open.IsEphemeral.ShouldBeFalse();
    }

    /// <summary>A command the member may not use is refused privately, as an unknown one.</summary>
    [Fact]
    public async Task SlashCommand_Unknown_IsAPrivateRefusal()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "nothing")
        );

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe("No command named `nothing` that you can use.");
    }

    [Fact]
    public async Task SlashCommand_FillsMentionAndMessage_AndLeavesEveryoneAsTyped()
    {
        await this.LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hug"),
            SlashOption.MentionableUser("mention", this.Guild.Moderator),
            SlashOption.String("message", "hi @everyone")
        );

        reply.Message["content"]!
            .GetValue<string>()
            .ShouldMatch($"^<@!?{this.Guild.Moderator.Id}> gets a hug: hi @everyone$");
        await this.WaitForUsesAsync(1);
    }

    [Fact]
    public async Task SlashCommand_AnEmbedCommand_RepliesWithAnEmbed()
    {
        await this.LearnAsync("rules", "Be nice", true, "ff0000");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "rules")
        );

        reply.Description.ShouldBe("Be nice");
        reply.Embed!["color"]!.GetValue<int>().ShouldBe(0xFF0000);
        await this.WaitForUsesAsync(1);
    }

    /// <summary>A restricted command works for a member with one of its roles, and silently does nothing otherwise.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlashCommand_Restricted_OnlyRunsForItsRoles(bool hasRole)
    {
        await this.LearnAsync("secret", "shh", allow: [this.Guild.ModeratorRoleId]);
        var invoker = hasRole ? this.Guild.Moderator : this.Guild.User1;

        var interaction = this._bot.RunSlashCommand(
            "command",
            invoker,
            SlashOption.String("command_name", "secret")
        );

        if (hasRole)
        {
            (await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit)).Json![
                "content"
            ]!
                .GetValue<string>()
                .ShouldBe("shh");
            await this.WaitForUsesAsync(1);
        }
        else
        {
            await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
            (await this.UsesAsync()).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task SlashCommand_ThatDoesNotExist_DeletesTheResponse()
    {
        var interaction = this._bot.RunSlashCommand(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "nope")
        );

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
    }

    [Fact]
    public async Task TextTrigger_PostsTheContent_AndRecordsTheUse()
    {
        await this.LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");

        (await this.WaitForPostAsync(this.Guild.General))["content"]!
            .GetValue<string>()
            .ShouldBe("Hello there!");
        (await GrimoireTestBot.EventuallyAsync(this.UsesAsync, uses => uses.Count == 1)).ShouldBe([
            (this.Guild.User1.Id, "hello"),
        ]);
    }

    [Fact]
    public async Task TextTrigger_FillsMentionFromTheFirstWord_AndMessageFromTheRest()
    {
        await this.LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(
            this.Guild.User1,
            this.Guild.General,
            $"!hug {this.Guild.Moderator.Mention} you are great"
        );

        (await this.WaitForPostAsync(this.Guild.General))["content"]!
            .GetValue<string>()
            .ShouldMatch($"^<@!?{this.Guild.Moderator.Id}> gets a hug: you are great$");
        await this.WaitForUsesAsync(1);
    }

    /// <summary>When the first word isn't a mention, it's part of the message, not dropped.</summary>
    [Fact]
    public async Task TextTrigger_WithoutAMention_KeepsTheWholeMessage()
    {
        await this.LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hug hello world");

        (await this.WaitForPostAsync(this.Guild.General))["content"]!
            .GetValue<string>()
            .ShouldEndWith("gets a hug: hello world");
        await this.WaitForUsesAsync(1);
    }

    /// <summary>
    ///     A stored command with a blank embed colour loads, and its embed goes out with no colour.
    /// </summary>
    [Fact]
    public async Task ALegacyCommandWithABlankColour_StillRuns()
    {
        await this.LearnAsync("rules", "Be nice", true, "ff0000");
        await database.Rows.BlankEmbedColour(new GuildId(this.Guild.Id), "rules");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!rules");

        var post = await this.WaitForPostAsync(this.Guild.General);
        post["embeds"]![0]!["description"]!.GetValue<string>().ShouldBe("Be nice");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Unknown names, messages from bots, restricted commands and a disabled module post nothing.</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("bot")]
    [InlineData("restricted")]
    [InlineData("module off")]
    public async Task TextTriggers_ThatShouldNotRun_PostNothing(string situation)
    {
        await this.LearnAsync(
            "hello",
            "Hello there!",
            allow: situation == "restricted" ? [this.Guild.ModeratorRoleId] : null
        );
        if (situation == "module off")
            await this._bot.SetModuleAsync(Module.Commands, false);

        this._bot.SendMessage(
            situation == "bot" ? this.Guild.Bot : this.Guild.User1,
            this.Guild.General,
            situation == "unknown" ? "!nope" : "!hello"
        );

        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.Guild.General.Id}/messages"
            )
        ).ShouldBeFalse();
        (await this.UsesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task TextTrigger_WhereTheBotCannotPost_IsReported()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this.LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(this.Guild.User1, this.Guild.Private, "!hello");

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith(
                    $"I could not post in {this.Guild.Private.Mention}.",
                    StringComparison.Ordinal
                ) == true
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A command made only of %Message renders empty when called without one: nothing is sent, and no use is
    ///     recorded.
    /// </summary>
    [Fact]
    public async Task TextTrigger_ThatRendersEmpty_PostsNothing_AndRecordsNoUse()
    {
        await this.LearnAsync("say", "%Message");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!say");

        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.Guild.General.Id}/messages"
            )
        ).ShouldBeFalse();
        (await this.UsesAsync()).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task SlashCommand_ThatRendersEmpty_DeletesTheResponse_AndRecordsNoUse()
    {
        await this.LearnAsync("say", "%Message");

        var interaction = this._bot.RunSlashCommand(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "say")
        );

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
        this._bot.Rest.Requests.Count(interaction.IsOriginalResponseEdit).ShouldBe(0);
        (await this.UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>A reply the bot isn't allowed to post isn't recorded as a use.</summary>
    [Fact]
    public async Task TextTrigger_WhereTheBotCannotPost_RecordsNoUse()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this.LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(this.Guild.User1, this.Guild.Private, "!hello");

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith(
                    $"I could not post in {this.Guild.Private.Mention}.",
                    StringComparison.Ordinal
                ) == true
        );
        (await this.UsesAsync()).ShouldBeEmpty();
    }

    private Task LearnAsync(
        string name,
        string content,
        bool embed = false,
        string? colour = null,
        ulong[]? allow = null
    ) => this._bot.LearnCommandAsync(name, content, embed, colour, allow);

    private async Task<JsonNode> WaitForPostAsync(FakeChannel channel) =>
        (
            await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{channel.Id}/messages"
            )
        ).Json!;

    /// <summary>Waits until at least <paramref name="count" /> uses are recorded, and returns them.</summary>
    private Task<List<(ulong, string)>> WaitForUsesAsync(int count) =>
        GrimoireTestBot.EventuallyAsync(this.UsesAsync, uses => uses.Count >= count);

    private Task<List<(ulong User, string Name)>> UsesAsync() => database.Rows.UsesAsync();
}
