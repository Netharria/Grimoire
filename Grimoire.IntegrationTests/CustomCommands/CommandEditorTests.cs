// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     The editor that <c>/Commands Learn</c> opens and the version picker that <c>/Commands History</c> opens, driven
///     through their modal, buttons and menus as a moderator would, down to the command a member then runs.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CommandEditorTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     A new name: the modal, the editor from its submit, a role menu, Save, the mod log, and then the command
    ///     answers.
    /// </summary>
    [Fact]
    public async Task Learn_ANewName_ModalThenEditorThenSave_AndTheCommandWorks()
    {
        var learn = await this.CommandsAsync("learn", "hello");
        var modal = this._bot.ModalOf(learn).ShouldNotBeNull();
        modal["title"]!.GetValue<string>().ShouldBe("New command !hello");

        var editor = await this.SubmitAsync(modal, "Hello there!");
        PreviewOf(editor).ShouldBe("Hello there!");
        ((int)editor["flags"]!.GetValue<long>() & (64 | 32768)).ShouldBe(64 | 32768);
        editor["components"]![0]!["content"]!
            .GetValue<string>()
            .ShouldStartWith("**Editing !hello**");

        editor = await this.AnswerOf(
            this._bot.ChooseRoles(
                this.Guild.Admin,
                editor,
                IdOf(editor, "deny"),
                this.Guild.KickerRoleId
            )
        );
        editor = await this.AnswerOf(
            this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "save"))
        );

        GrimoireTestBot.ComponentIds(editor).ShouldBeEmpty();
        var saved = (await this.VersionsAsync("hello")).ShouldHaveSingleItem();
        saved.Content.Value.ShouldBe("Hello there!");
        saved.Author.ShouldBe(new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id)));
        saved.Access.Deny.ShouldHaveSingleItem().ShouldBe(new RoleId(this.Guild.KickerRoleId));
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]
                ?.GetValue<string>()
                .StartsWith(
                    $"{this.Guild.Admin.Mention} asked {this.Guild.Bot.Mention} to learn a new command: hello",
                    StringComparison.Ordinal
                ) == true
        );

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");
        (await this.WaitForGeneralPostAsync())["content"]!
            .GetValue<string>()
            .ShouldBe("Hello there!");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An existing name opens the editor on its current version, and Edit text opens the modal from it.</summary>
    [Fact]
    public async Task Learn_AnExistingName_OpensTheEditor_WhoseEditTextChangesIt()
    {
        await this._bot.LearnCommandAsync("hello", "Hi there");

        var learn = await this.CommandsAsync("learn", "hello");
        this._bot.ModalOf(learn).ShouldBeNull();
        var editor = this._bot.ResponseMessageOf(learn).ShouldNotBeNull();
        PreviewOf(editor).ShouldBe("Hi there");

        var edit = this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "edit"));
        await this._bot.Rest.WaitForRequestAsync(edit.IsCallback);
        var modal = this._bot.ModalOf(edit).ShouldNotBeNull();
        editor = await this.SubmitAsync(modal, "Hi again", editor);
        PreviewOf(editor).ShouldBe("Hi again");
        await this.AnswerOf(this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "save")));

        (await this.VersionsAsync("hello")).Count.ShouldBe(2);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");
        (await this.WaitForGeneralPostAsync())["content"]!.GetValue<string>().ShouldBe("Hi again");
    }

    /// <summary>
    ///     Embed in the format menu shows the colour button; its modal sets the colour, and Save keeps it.
    /// </summary>
    [Fact]
    public async Task Learn_AnEmbed_WithAColourFromItsOwnModal()
    {
        var editor = await this.SubmitAsync(
            this._bot.ModalOf(await this.CommandsAsync("learn", "rules")).ShouldNotBeNull(),
            "Be nice"
        );
        GrimoireTestBot
            .ComponentIds(editor)
            .ShouldNotContain(id => id.StartsWith("cc:colour:", StringComparison.Ordinal));

        editor = await this.AnswerOf(
            this._bot.ChooseInSelect(this.Guild.Admin, editor, IdOf(editor, "format"), "embed")
        );
        var colour = this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "colour"));
        await this._bot.Rest.WaitForRequestAsync(colour.IsCallback);
        var modal = this._bot.ModalOf(colour).ShouldNotBeNull();
        modal["title"]!.GetValue<string>().ShouldBe("Embed colour for !rules");
        editor = await this.AnswerOf(
            this._bot.SubmitModal(
                this.Guild.Admin,
                modal,
                new Dictionary<string, string> { ["colour"] = "#ff00aa" },
                editor
            )
        );
        PreviewOf(editor).ShouldBe("Be nice");
        await this.AnswerOf(this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "save")));

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "rules")
        );
        reply.Description.ShouldBe("Be nice");
        reply.Embed!["color"]!.GetValue<int>().ShouldBe(0xFF00AA);
    }

    /// <summary>The owner and an Administrator pass the Manage Server gate.</summary>
    [Theory]
    [InlineData("owner")]
    [InlineData("admin")]
    public async Task TheOwnerAndAnAdministrator_CanLearn(string who)
    {
        var invoker = who == "owner" ? this.Guild.Owner : this.Guild.Admin;
        var learn = this._bot.RunSlashCommand(
            "commands",
            invoker,
            SlashOption.Subcommand("learn", SlashOption.String("name", "hello"))
        );
        await this._bot.Rest.WaitForRequestAsync(learn.IsCallback);
        var modal = this._bot.ModalOf(learn).ShouldNotBeNull();

        var submit = this._bot.SubmitModal(
            invoker,
            modal,
            new Dictionary<string, string> { ["text"] = "hi" }
        );
        await this._bot.Rest.WaitForRequestAsync(submit.IsCallback);
        var editor = this._bot.ResponseMessageOf(submit).ShouldNotBeNull();
        await this.AnswerOf(this._bot.ClickButton(invoker, editor, IdOf(editor, "save")));

        (await this.VersionsAsync("hello"))
            .ShouldHaveSingleItem()
            .Author.ShouldBe(new ModerationActor.Moderator(new ModeratorId(invoker.Id)));
    }

    /// <summary>With no mod log set, Save still works and posts nowhere.</summary>
    [Fact]
    public async Task WithoutAModLog_SaveStillWorks()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, null);

        var editor = await this.SubmitAsync(
            this._bot.ModalOf(await this.CommandsAsync("learn", "hello")).ShouldNotBeNull(),
            "hi"
        );
        await this.AnswerOf(this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "save")));

        (await this.VersionsAsync("hello")).ShouldHaveSingleItem();
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path.StartsWith("channels/", StringComparison.Ordinal)
                && request.Path.EndsWith("/messages", StringComparison.Ordinal)
            )
        ).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>History, pick the older version, its preview, Restore, the mod log, and the command answers with it.</summary>
    [Fact]
    public async Task History_PickAnOlderVersion_AndRestoreIt()
    {
        var first = DateTimeOffset.UtcNow.AddHours(-2);
        await this._bot.LearnCommandAsync("hello", "first", true, "ff0000", at: first);
        await this._bot.LearnCommandAsync("hello", "second", at: first.AddHours(1));

        var picker = this
            ._bot.ResponseMessageOf(await this.CommandsAsync("history", "hello"))
            .ShouldNotBeNull();
        PreviewOf(picker).ShouldBe("second");
        Options(picker)
            .Select(option => option["label"]!.GetValue<string>()[..2])
            .ShouldBe(["v2", "v1"]);

        picker = await this.AnswerOf(
            this._bot.ChooseInSelect(
                this.Guild.Admin,
                picker,
                IdOf(picker, "pick"),
                Options(picker)[1]["value"]!.GetValue<string>()
            )
        );
        PreviewOf(picker).ShouldBe("first");
        picker = await this.AnswerOf(
            this._bot.ClickButton(this.Guild.Admin, picker, IdOf(picker, "restore"))
        );

        StatusOf(picker).ShouldStartWith("✅ Restored !hello to version 1");
        (await this.VersionsAsync("hello")).Count.ShouldBe(3);
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]
                ?.GetValue<string>()
                .StartsWith(
                    $"{this.Guild.Admin.Mention} reverted command `hello`",
                    StringComparison.Ordinal
                ) == true
        );

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );
        reply.Description.ShouldBe("first");
        reply.Embed!["color"]!.GetValue<int>().ShouldBe(0xFF0000);
    }

    /// <summary>History, pick a version, Edit this version, change it in the modal, Save: a new version.</summary>
    [Fact]
    public async Task History_EditAnOlderVersion_AndSaveIt()
    {
        var first = DateTimeOffset.UtcNow.AddHours(-2);
        await this._bot.LearnCommandAsync("hello", "first", at: first);
        await this._bot.LearnCommandAsync("hello", "second", at: first.AddHours(1));
        var picker = this
            ._bot.ResponseMessageOf(await this.CommandsAsync("history", "hello"))
            .ShouldNotBeNull();
        picker = await this.AnswerOf(
            this._bot.ChooseInSelect(
                this.Guild.Admin,
                picker,
                IdOf(picker, "pick"),
                Options(picker)[1]["value"]!.GetValue<string>()
            )
        );

        var editor = await this.AnswerOf(
            this._bot.ClickButton(this.Guild.Admin, picker, IdOf(picker, "edit_version"))
        );
        PreviewOf(editor).ShouldBe("first");
        var edit = this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "edit"));
        await this._bot.Rest.WaitForRequestAsync(edit.IsCallback);
        editor = await this.SubmitAsync(
            this._bot.ModalOf(edit).ShouldNotBeNull(),
            "first, edited",
            editor
        );
        await this.AnswerOf(this._bot.ClickButton(this.Guild.Admin, editor, IdOf(editor, "save")));

        (await this.VersionsAsync("hello"))
            .MaxBy(version => version.CreatedAt)!
            .Content.Value.ShouldBe("first, edited");
    }

    /// <summary>History of a name with no versions says so and opens nothing.</summary>
    [Fact]
    public async Task History_OfAnUnknownName_SaysSo() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                this.Guild.Admin,
                SlashOption.Subcommand("history", SlashOption.String("name", "nope"))
            )
        ).Description.ShouldBe("No command named `nope` exists.");

    /// <summary>A member without Manage Server can't use someone's editor: the press is refused, privately.</summary>
    [Fact]
    public async Task AMemberWithoutManageServer_IsRefusedOnTheEditor()
    {
        await this._bot.LearnCommandAsync("hello", "Hi there");
        var editor = this
            ._bot.ResponseMessageOf(await this.CommandsAsync("learn", "hello"))
            .ShouldNotBeNull();

        var press = this._bot.ClickButton(this.Guild.User1, editor, IdOf(editor, "save"));

        var refusal = (await this._bot.Rest.WaitForRequestAsync(press.IsCallback)).Json!;
        refusal["data"]!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe("You need the Manage Server permission to do this.");
        (await this.VersionsAsync("hello")).Count.ShouldBe(1);
    }

    private async Task<FakeInteraction> CommandsAsync(string subcommand, string name)
    {
        var interaction = this._bot.RunSlashCommand(
            "commands",
            this.Guild.Admin,
            SlashOption.Subcommand(subcommand, SlashOption.String("name", name))
        );
        await this._bot.Rest.WaitForRequestAsync(interaction.IsCallback);
        return interaction;
    }

    /// <summary>Submits the modal and returns the editor it answers with: a new message, or the one it sits on.</summary>
    private async Task<JsonObject> SubmitAsync(
        JsonObject modal,
        string text,
        JsonObject? message = null
    ) =>
        await this.AnswerOf(
            this._bot.SubmitModal(
                this.Guild.Admin,
                modal,
                new Dictionary<string, string> { ["text"] = text },
                message
            )
        );

    /// <summary>The message as the interaction's answer left it.</summary>
    private async Task<JsonObject> AnswerOf(FakeInteraction interaction)
    {
        await this._bot.Rest.WaitForRequestAsync(interaction.IsCallback);
        return this._bot.ResponseMessageOf(interaction).ShouldNotBeNull();
    }

    /// <summary>
    ///     The preview's text: the last text or box above the divider, under the heading. Component types: 10 text,
    ///     14 divider, 17 box.
    /// </summary>
    private static string PreviewOf(JsonObject message) =>
        TextOf(
            message["components"]!
                .AsArray()
                .TakeWhile(component => component!["type"]!.GetValue<int>() != 14)
                .Last()!
        );

    /// <summary>The last line of text: the status, or a closed message's outcome.</summary>
    private static string StatusOf(JsonObject message) =>
        TextOf(
            message["components"]!
                .AsArray()
                .Last(component => component!["type"]!.GetValue<int>() == 10)!
        );

    private static string TextOf(JsonNode component) =>
        component["type"]!.GetValue<int>() == 17
            ? component["components"]![0]!["content"]!.GetValue<string>()
            : component["content"]!.GetValue<string>();

    private static string IdOf(JsonObject message, string action) =>
        GrimoireTestBot
            .ComponentIds(message)
            .Single(id => id.StartsWith($"cc:{action}:", StringComparison.Ordinal));

    /// <summary>The version menu's entries that are versions, newest first.</summary>
    private static List<JsonNode> Options(JsonObject picker) =>
        [
            .. picker["components"]!
                .AsArray()
                .SelectMany(row => row!["components"]?.AsArray() ?? [])
                .Where(component =>
                    component!
                        ["custom_id"]
                        ?.GetValue<string>()
                        .StartsWith("cc:pick:", StringComparison.Ordinal) == true
                )
                .SelectMany(select => select!["options"]!.AsArray())
                .Where(option => option!["label"]!.GetValue<string>().StartsWith('v'))
                .Select(option => option!),
        ];

    private async Task<JsonNode> WaitForGeneralPostAsync() =>
        (
            await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.Guild.General.Id}/messages"
            )
        ).Json!;

    private Task<Seq<LearnedCommand>> VersionsAsync(string name) =>
        database.Rows.VersionsAsync(this.GuildId, name);
}
