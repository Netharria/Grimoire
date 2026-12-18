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
        await LearnAsync("hello", "Hello there!");

        var reply = await this._bot.RunSlashCommandAndWaitAsync("command", Guild.User1,
            SlashOption.String("command_name", "hello"));

        reply.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        (await WaitForUsesAsync(1)).ShouldBe([(Guild.User1.Id, "hello")]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>In a thread locked against the member, the reply is private; outside it, public.</summary>
    [Fact]
    public async Task SlashCommand_InALockedThread_RepliesPrivately()
    {
        await LearnAsync("hello", "Hello there!");
        await this._bot.LockThreadAsync(Guild.PublicThread, TimeSpan.FromMinutes(5));

        var locked = await this._bot.RunSlashCommandAndWaitAsync(Guild.PublicThread, "command", Guild.User1,
            SlashOption.String("command_name", "hello"));
        var open = await this._bot.RunSlashCommandAndWaitAsync(Guild.General, "command", Guild.User1,
            SlashOption.String("command_name", "hello"));

        locked.IsEphemeral.ShouldBeTrue();
        locked.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        open.IsEphemeral.ShouldBeFalse();
    }

    /// <summary>A command the member may not use is refused privately, as an unknown one.</summary>
    [Fact]
    public async Task SlashCommand_Unknown_IsAPrivateRefusal()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("command", Guild.User1,
            SlashOption.String("command_name", "nothing"));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe("No command named `nothing` that you can use.");
    }

    [Fact]
    public async Task SlashCommand_FillsMentionAndMessage_AndLeavesEveryoneAsTyped()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await this._bot.RunSlashCommandAndWaitAsync("command", Guild.User1,
            SlashOption.String("command_name", "hug"),
            SlashOption.MentionableUser("mention", Guild.Moderator), SlashOption.String("message", "hi @everyone"));

        reply.Message["content"]!.GetValue<string>()
            .ShouldMatch($"^<@!?{Guild.Moderator.Id}> gets a hug: hi @everyone$");
        await WaitForUsesAsync(1);
    }

    [Fact]
    public async Task SlashCommand_AnEmbedCommand_RepliesWithAnEmbed()
    {
        await LearnAsync("rules", "Be nice", SlashOption.Boolean("embed", true),
            SlashOption.String("embed_color", "ff0000"));

        var reply = await this._bot.RunSlashCommandAndWaitAsync("command", Guild.User1,
            SlashOption.String("command_name", "rules"));

        reply.Description.ShouldBe("Be nice");
        reply.Embed!["color"]!.GetValue<int>().ShouldBe(0xFF0000);
        await WaitForUsesAsync(1);
    }

    /// <summary>A restricted command works for a member with one of its roles, and silently does nothing otherwise.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlashCommand_Restricted_OnlyRunsForItsRoles(bool hasRole)
    {
        await LearnAsync("secret", "shh", SlashOption.Boolean("restricted_use", true),
            SlashOption.Role("permission_role_0", Guild.ModeratorRoleId));
        var invoker = hasRole ? Guild.Moderator : Guild.User1;

        var interaction = this._bot.RunSlashCommand("command", invoker, SlashOption.String("command_name", "secret"));

        if (hasRole)
        {
            (await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit)).Json!["content"]!
                .GetValue<string>().ShouldBe("shh");
            await WaitForUsesAsync(1);
        }
        else
        {
            await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
            (await UsesAsync()).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task SlashCommand_ThatDoesNotExist_DeletesTheResponse()
    {
        var interaction = this._bot.RunSlashCommand("command", Guild.User1, SlashOption.String("command_name", "nope"));

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
    }

    [Fact]
    public async Task TextTrigger_PostsTheContent_AndRecordsTheUse()
    {
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.General, "!hello");

        (await WaitForPostAsync(Guild.General))["content"]!.GetValue<string>().ShouldBe("Hello there!");
        (await GrimoireTestBot.EventuallyAsync(UsesAsync, uses => uses.Count == 1)).ShouldBe(
            [(Guild.User1.Id, "hello")]);
    }

    [Fact]
    public async Task TextTrigger_FillsMentionFromTheFirstWord_AndMessageFromTheRest()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, $"!hug {Guild.Moderator.Mention} you are great");

        (await WaitForPostAsync(Guild.General))["content"]!.GetValue<string>()
            .ShouldMatch($"^<@!?{Guild.Moderator.Id}> gets a hug: you are great$");
        await WaitForUsesAsync(1);
    }

    /// <summary>When the first word isn't a mention, it's part of the message, not dropped.</summary>
    [Fact]
    public async Task TextTrigger_WithoutAMention_KeepsTheWholeMessage()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        this._bot.SendMessage(Guild.User1, Guild.General, "!hug hello world");

        (await WaitForPostAsync(Guild.General))["content"]!.GetValue<string>().ShouldEndWith("gets a hug: hello world");
        await WaitForUsesAsync(1);
    }

    /// <summary>
    ///     A stored command with a blank embed colour loads, and its embed goes out with no colour.
    /// </summary>
    [Fact]
    public async Task ALegacyCommandWithABlankColour_StillRuns()
    {
        await LearnAsync("rules", "Be nice", SlashOption.Boolean("embed", true),
            SlashOption.String("embed_color", "ff0000"));
        await using (var dbContext = database.CreateDbContext())
        {
            var entity = dbContext.Model.FindEntityType(typeof(EmbedCustomCommand))!;
            var column = entity.FindProperty(nameof(EmbedCustomCommand.EmbedColor))!.GetColumnName();
            await dbContext.Database.ExecuteSqlRawAsync(
                $"""UPDATE "{entity.GetSchema() ?? "public"}"."{entity.GetTableName()}" SET "{column}" = '   ' """,
                Token);
        }

        this._bot.SendMessage(Guild.User1, Guild.General, "!rules");

        var post = await WaitForPostAsync(Guild.General);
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
        await LearnAsync("hello", "Hello there!", situation == "restricted"
            ?
            [
                SlashOption.Boolean("restricted_use", true),
                SlashOption.Role("permission_role_0", Guild.ModeratorRoleId)
            ]
            : []);
        if (situation == "module off")
            await this._bot.SetModuleAsync(Module.Commands, false);

        this._bot.SendMessage(situation == "bot" ? Guild.Bot : Guild.User1, Guild.General,
            situation == "unknown" ? "!nope" : "!hello");

        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Post
                                                           && request.Path == $"channels/{Guild.General.Id}/messages"))
            .ShouldBeFalse();
        (await UsesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task TextTrigger_WhereTheBotCannotPost_IsReported()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.Private, "!hello");

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.StartsWith(
            $"I could not post in {Guild.Private.Mention}.", StringComparison.Ordinal) == true);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A command made only of %Message renders empty when called without one: nothing is sent, and no use is
    ///     recorded.
    /// </summary>
    [Fact]
    public async Task TextTrigger_ThatRendersEmpty_PostsNothing_AndRecordsNoUse()
    {
        await LearnAsync("say", "%Message");

        this._bot.SendMessage(Guild.User1, Guild.General, "!say");

        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Post
                                                           && request.Path == $"channels/{Guild.General.Id}/messages"))
            .ShouldBeFalse();
        (await UsesAsync()).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task SlashCommand_ThatRendersEmpty_DeletesTheResponse_AndRecordsNoUse()
    {
        await LearnAsync("say", "%Message");

        var interaction = this._bot.RunSlashCommand("command", Guild.User1, SlashOption.String("command_name", "say"));

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
        this._bot.Rest.Requests.Count(interaction.IsOriginalResponseEdit).ShouldBe(0);
        (await UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>A reply the bot isn't allowed to post isn't recorded as a use.</summary>
    [Fact]
    public async Task TextTrigger_WhereTheBotCannotPost_RecordsNoUse()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await LearnAsync("hello", "Hello there!");

        this._bot.SendMessage(Guild.User1, Guild.Private, "!hello");

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.StartsWith(
            $"I could not post in {Guild.Private.Mention}.", StringComparison.Ordinal) == true);
        (await UsesAsync()).ShouldBeEmpty();
    }

    private Task<FakeReply> LearnAsync(string name, string content, params SlashOption[] options)
        => this._bot.RunSlashCommandAndWaitAsync("commands", Guild.Admin, SlashOption.Subcommand("learn",
            [SlashOption.String("name", name), SlashOption.String("content", content), .. options]));

    private async Task<JsonNode> WaitForPostAsync(FakeChannel channel)
        => (await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                && request.Path == $"channels/{channel.Id}/messages"))
            .Json!;

    /// <summary>Waits until at least <paramref name="count" /> uses are recorded, and returns them.</summary>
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
