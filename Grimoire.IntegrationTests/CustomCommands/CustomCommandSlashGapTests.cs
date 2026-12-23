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
///     <c>/Command</c> cases past what <see cref="CustomCommandUseTests" /> covers, and who a reply pings.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CustomCommandSlashGapTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>An embed command with no colour sends an embed with none, and Discord's default shows.</summary>
    [Fact]
    public async Task AnEmbedCommand_WithoutAColour_SendsNoColour()
    {
        await LearnAsync("rules", "Be nice", true);

        var reply = await CallAsync(Guild.User1, "rules");

        reply.Description.ShouldBe("Be nice");
        reply.Embed!["color"].ShouldBeNull();
        await WaitForUsesAsync(1);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A role as the mention shows the role's mention. A member who can't ping that role (it isn't mentionable, and
    ///     they lack Mention Everyone) doesn't make the bot ping it.
    /// </summary>
    [Fact]
    public async Task ARoleAsTheMention_FromAMemberWhoCannotPingIt_IsShownWithoutAPing()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await CallAsync(
            Guild.User1,
            "hug",
            SlashOption.MentionableRole("mention", Guild.ModeratorRoleId)
        );

        reply.Message["content"]!
            .GetValue<string>()
            .ShouldBe($"<@&{Guild.ModeratorRoleId}> gets a hug: ");
        ShouldPingNobody(reply.Message["allowed_mentions"]);
        await WaitForUsesAsync(1);
    }

    /// <summary>A role mention from an administrator pings the role.</summary>
    [Fact]
    public async Task ARoleAsTheMention_FromAnAdministrator_PingsThatRole()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await CallAsync(
            Guild.Admin,
            "hug",
            SlashOption.MentionableRole("mention", Guild.ModeratorRoleId)
        );

        reply.Message["allowed_mentions"]!["roles"]!
            .AsArray()
            .Select(role => role!.ToString())
            .ShouldBe([FakeUser.Snowflake(Guild.ModeratorRoleId)]);
        await WaitForUsesAsync(1);
    }

    /// <summary>The @everyone role as the mention never becomes a mass ping.</summary>
    [Fact]
    public async Task TheEveryoneRoleAsTheMention_DoesNotPingEveryone()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await CallAsync(
            Guild.User1,
            "hug",
            SlashOption.MentionableRole("mention", Guild.Id)
        );

        var content = reply.Message["content"]!.GetValue<string>();
        content.ShouldNotContain($"<@&{Guild.Id}>");
        content.ShouldNotContain("@everyone");
        (
            reply
                .Message["allowed_mentions"]
                ?["parse"]?.AsArray()
                .Select(kind => kind!.GetValue<string>())
            ?? []
        ).ShouldNotContain("everyone");
        await WaitForUsesAsync(1);
    }

    /// <summary>Without a mention or message, both placeholders are removed.</summary>
    [Fact]
    public async Task WithoutMentionOrMessage_ThePlaceholdersAreRemoved()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        (await CallAsync(Guild.User1, "hug")).Message["content"]!
            .GetValue<string>()
            .ShouldBe(" gets a hug: ");
        await WaitForUsesAsync(1);
    }

    /// <summary><c>@everyone</c> in the content shows, and pings nobody.</summary>
    [Fact]
    public async Task EveryoneInTheContent_PingsNobody()
    {
        await LearnAsync("look", "@everyone look");

        var reply = await CallAsync(Guild.User1, "look");

        reply.Message["content"]!.GetValue<string>().ShouldBe("@everyone look");
        ShouldPingNobody(reply.Message["allowed_mentions"]);
        await WaitForUsesAsync(1);
    }

    /// <summary>The member given as the mention is pinged, and nobody else.</summary>
    [Fact]
    public async Task TheMentionedMember_IsPinged()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");

        var reply = await CallAsync(
            Guild.User1,
            "hug",
            SlashOption.MentionableUser("mention", Guild.Moderator),
            SlashOption.String("message", $"and {Guild.Admin.Mention}")
        );

        var allowed = reply.Message["allowed_mentions"]!;
        allowed["users"]!
            .AsArray()
            .Select(user => user!.ToString())
            .ShouldBe([FakeUser.Snowflake(Guild.Moderator.Id)]);
        (allowed["parse"]?.AsArray() ?? []).ShouldBeEmpty();
        await WaitForUsesAsync(1);
    }

    /// <summary>
    ///     The message is left as typed, and a role or <c>@here</c> in it pings nobody.
    /// </summary>
    [Fact]
    public async Task MentionsInTheMessage_AreLeftAsTyped_AndPingNobody()
    {
        await LearnAsync("hug", "%Mention gets a hug: %Message");
        var typed = $"<@&{Guild.ModeratorRoleId}> and @here";

        var reply = await CallAsync(Guild.User1, "hug", SlashOption.String("message", typed));

        reply.Message["content"]!.GetValue<string>().ShouldBe($" gets a hug: {typed}");
        ShouldPingNobody(reply.Message["allowed_mentions"]);
        await WaitForUsesAsync(1);
    }

    /// <summary>A reply over Discord's 2000 characters is cut, ending in an ellipsis.</summary>
    [Fact]
    public async Task ALongReply_IsCutTo2000Characters()
    {
        await LearnAsync("long", new string('x', 1980) + "%Message");

        var reply = await CallAsync(
            Guild.User1,
            "long",
            SlashOption.String("message", new string('y', 100))
        );

        var content = reply.Message["content"]!.GetValue<string>();
        content.Length.ShouldBe(2000);
        content.ShouldEndWith("y…");
        await WaitForUsesAsync(1);
    }

    /// <summary>A name with a space fails the name converter, and DSharpPlus reports a parse error.</summary>
    [Fact]
    public async Task ANameWithASpace_IsAParseError()
    {
        var reply = await CallAsync(Guild.User1, "two words");

        reply.Description.ShouldBe("Failed to parse command_name.");
        (await UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>With the Commands module off, /Command says so and records nothing.</summary>
    [Fact]
    public async Task WithTheModuleDisabled_SaysSo()
    {
        await LearnAsync("hello", "Hello there!");
        await this._bot.SetModuleAsync(Module.Commands, false);

        (await CallAsync(Guild.User1, "hello")).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (await UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>An interaction reply works in a channel the bot can't view or post in.</summary>
    [Fact]
    public async Task InAChannelTheBotCannotPostIn_TheReplyStillWorks()
    {
        await LearnAsync("hello", "Hello there!");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            Guild.Private,
            "command",
            Guild.Admin,
            SlashOption.String("command_name", "hello")
        );

        reply.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        await WaitForUsesAsync(1);
    }

    /// <summary>A command learned only in another guild isn't found here.</summary>
    [Fact]
    public async Task ACommandFromAnotherGuild_IsNotFound()
    {
        var second = this._bot.SecondGuild!;
        await this._bot.SetModuleAsync(Module.Commands, true, second);
        await this._bot.LearnCommandAsync("hello", "from B", guild: second);

        var interaction = this._bot.RunSlashCommand(
            "command",
            Guild.User1,
            SlashOption.String("command_name", "hello")
        );

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseDelete);
        this._bot.Rest.Requests.Count(interaction.IsOriginalResponseEdit).ShouldBe(0);
        (await UsesAsync()).ShouldBeEmpty();
    }

    private static void ShouldPingNobody(JsonNode? allowedMentions)
    {
        allowedMentions.ShouldNotBeNull();
        (allowedMentions["parse"]?.AsArray() ?? []).ShouldBeEmpty();
        (allowedMentions["users"]?.AsArray() ?? []).ShouldBeEmpty();
        (allowedMentions["roles"]?.AsArray() ?? []).ShouldBeEmpty();
    }

    private Task<FakeReply> CallAsync(
        FakeUser invoker,
        string name,
        params SlashOption[] options
    ) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "command",
            invoker,
            [SlashOption.String("command_name", name), .. options]
        );

    private Task LearnAsync(
        string name,
        string content,
        bool embed = false,
        string? colour = null,
        ulong[]? allow = null
    ) => this._bot.LearnCommandAsync(name, content, embed, colour, allow);

    private Task<List<(ulong, string)>> WaitForUsesAsync(int count) =>
        GrimoireTestBot.EventuallyAsync(UsesAsync, uses => uses.Count >= count);

    private Task<List<(ulong User, string Name)>> UsesAsync() => database.Rows.UsesAsync();
}
