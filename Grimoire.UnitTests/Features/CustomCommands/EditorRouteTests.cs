// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Features.Moderation;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary><c>/Commands Learn</c>'s opening, the editor's changes, Save and Cancel.</summary>
public sealed class EditorRouteTests
{
    private readonly TestEnv _env = new();

    public EditorRouteTests()
    {
        CallFixture.Seed(this._env.Discord);
    }

    private static DraftToken First => FakeCommandDrafts.Token(1);

    private Task<Fin<Opening>> Open(string name = "hello") =>
        this._env.Run(
            OpenEditor<CommandRuntime>.Run(
                LearnRequest
                    .Validate(
                        CallFixture.Slash("Commands Learn"),
                        new LearnInput(CallFixture.Call(), name, false)
                    )
                    .ShouldSucceed()
            )
        );

    private Task<Fin<Answer>> Press(
        Func<Interaction, ModeratorCall, Eff<GrimoireRuntime, Answer>> route,
        Interaction interaction,
        TimeSpan? after = null
    ) => this._env.Run(route(interaction, Call(after)));

    private Option<CommandDraft> Kept(DraftToken? token = null) =>
        this
            ._env.CommandDrafts.Of(
                CallFixture.Guild,
                CallFixture.Moderator,
                token ?? First,
                CallFixture.At
            )
            .Bind(session => session is EditorSession.Editing(var draft) ? Some(draft) : None);

    private Seq<object> SavesCounted =>
        this._env.Telemetry.Counts.Choose(count =>
            count.Tags.Find(CustomCommandTelemetry.CustomCommandSave)
        );

    private void SaveReturns(DateTimeOffset? newest, bool saved = true) =>
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(saved, newest, 0)
        );

    [Fact]
    public void Learn_ABuiltInName_IsRefused() =>
        LearnRequest
            .Validate(
                CallFixture.Slash("Commands Learn"),
                new LearnInput(CallFixture.Call(), "ban", true)
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>();

    [Fact]
    public async Task Learn_ANewName_OpensTheModal_AndKeepsABlankDraft()
    {
        var opening = (await this.Open()).ShouldSucceed().ShouldBeOfType<Opening.Modal>();

        opening.Form.CustomId.ShouldBe("cc:submit:token001");
        this.Kept().ShouldBeSome().Text.ShouldBeEmpty();
    }

    [Fact]
    public async Task Learn_AnExistingName_OpensTheEditorOnItsCurrentVersion()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Command("hello", "Hi there"));

        var opening = (await this.Open()).ShouldSucceed().ShouldBeOfType<Opening.Message>();

        PreviewText(opening.Content).ShouldBe("Hi there");
        ComponentIds(opening.Content).ShouldContain("cc:save:token001");
        this.Kept().ShouldBeSome().Changed.ShouldBeFalse();
    }

    [Fact]
    public async Task Learn_DropsRolesTheServerNoLongerHas()
    {
        this._env.Discord.Has(
            new RoleSnapshot(
                Members,
                CallFixture.Guild,
                "Members",
                1,
                DiscordPermissions.None,
                false
            )
        );
        this._env.CommandCatalog.Has(
            CallFixture.Guild,
            Command("hello", "Hi", access: new CommandAccess([Members], [Muted]))
        );

        await this.Open();

        this.Kept().ShouldBeSome().Access.ShouldBe(new CommandAccess([Members], []));
    }

    [Fact]
    public async Task Learn_ACommandWithoutRoles_DoesntReadTheServer()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Command("hello", "Hi"));

        await this.Open();

        this._env.Journal.Entries.ShouldNotContain(entry => entry.Contains("GetLayout"));
    }

    [Fact]
    public async Task Edit_OpensTheModal_FilledWithTheDraft()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Command("hello", "Hi there"));
        await this.Open();

        var modal = (
            await this.Press(EditDraft<GrimoireRuntime>.Edit, Pressed(EditorIds.Edit, First))
        )
            .ShouldSucceed()
            .ShouldBeOfType<Answer.Modal>();

        modal.Form.Title.ShouldBe("Edit !hello");
    }

    [Fact]
    public async Task Submit_SetsTheText_AndRedrawsTheEditor()
    {
        await this.Open();

        var answer = (
            await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hello %Mention"))
        ).ShouldSucceed();

        Update(answer, PreviewText).ShouldBe($"Hello <@{CallFixture.Moderator.Value}>");
        this.Kept().ShouldBeSome().Text.ShouldBe("Hello %Mention");
    }

    [Fact]
    public async Task Colour_OpensTheColourModal_FilledWithTheDraftsColour()
    {
        await this.Open();
        await this.Press(
            EditDraft<GrimoireRuntime>.Format,
            Pressed(EditorIds.Format, First, EditorIds.Embed)
        );
        await this.Press(EditDraft<GrimoireRuntime>.ColourSubmit, ColourSubmitted(First, "123456"));

        var answer = (
            await this.Press(EditDraft<GrimoireRuntime>.Colour, Pressed(EditorIds.Colour, First))
        ).ShouldSucceed();

        var modal = answer.ShouldBeOfType<Answer.Modal>().Form;
        modal.CustomId.ShouldBe("cc:colour_submit:token001");
        modal
            .Components.OfType<DiscordLabelComponent>()
            .Select(label => label.Component)
            .OfType<DiscordTextInputComponent>()
            .Single()
            .Value.ShouldBe("123456");
    }

    [Fact]
    public async Task ColourSubmit_SetsTheColour_AndRedrawsTheEmbedInIt()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hi"));
        await this.Press(
            EditDraft<GrimoireRuntime>.Format,
            Pressed(EditorIds.Format, First, EditorIds.Embed)
        );

        var answer = (
            await this.Press(
                EditDraft<GrimoireRuntime>.ColourSubmit,
                ColourSubmitted(First, " #12ab34 ")
            )
        ).ShouldSucceed();

        this.Kept().ShouldBeSome().Colour.ShouldBe("#12ab34");
        Update(answer, Preview)
            .ShouldBeOfType<DiscordContainerComponent>()
            .Color.ShouldBe(new DiscordColor(0x12AB34));
    }

    [Fact]
    public async Task ColourSubmit_AfterTheDraftExpired_ClosesTheEditor()
    {
        await this.Open();

        var answer = (
            await this.Press(
                EditDraft<GrimoireRuntime>.ColourSubmit,
                ColourSubmitted(First, "123456"),
                TimeSpan.FromMinutes(31)
            )
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe(EditDraft<GrimoireRuntime>.Expired);
    }

    [Fact]
    public async Task Submit_AfterTheDraftExpired_HandsTheTypedTextBack()
    {
        await this.Open();

        var answer = (
            await this.Press(
                EditDraft<GrimoireRuntime>.Submit,
                Submitted(First, "my long text"),
                TimeSpan.FromMinutes(31)
            )
        ).ShouldSucceed();

        var text = Update(answer, Status);
        text.ShouldStartWith(EditDraft<GrimoireRuntime>.Expired);
        text.ShouldContain("my long text");
        Update(answer, Components).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnotherModeratorsToken_FindsNoDraft()
    {
        await this.Open();
        var other = Pressed(EditorIds.Format, First, EditorIds.Embed) with
        {
            Invocation = CallFixture.Slash("interaction format") with { User = new UserId(77) },
        };

        var answer = (await this.Press(EditDraft<GrimoireRuntime>.Format, other)).ShouldSucceed();

        Update(answer, Status).ShouldBe(EditDraft<GrimoireRuntime>.Expired);
        this.Kept().ShouldBeSome().Format.ShouldBe(DraftFormat.Plain);
    }

    [Fact]
    public async Task Format_SwitchesToAnEmbed()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hi"));

        var answer = (
            await this.Press(
                EditDraft<GrimoireRuntime>.Format,
                Pressed(EditorIds.Format, First, EditorIds.Embed)
            )
        ).ShouldSucceed();

        Update(answer, Preview).ShouldBeOfType<DiscordContainerComponent>();
        this.Kept().ShouldBeSome().Format.ShouldBe(DraftFormat.Embed);
    }

    [Fact]
    public async Task TheRoleMenus_SetTheLists_IgnoringValuesThatArentIds()
    {
        await this.Open();

        await this.Press(
            EditDraft<GrimoireRuntime>.Allow,
            Pressed(EditorIds.Allow, First, "500", "nope")
        );
        await this.Press(EditDraft<GrimoireRuntime>.Deny, Pressed(EditorIds.Deny, First, "501"));

        this.Kept().ShouldBeSome().Access.ShouldBe(new CommandAccess([Members], [Muted]));
    }

    [Fact]
    public async Task Save_WritesTheVersionBasedOnTheOpenedOne_ForgetsTheCatalog_AndLogsIt()
    {
        var current = Command("hello", "Hi");
        this._env.CommandCatalog.Has(CallFixture.Guild, current);
        this.SaveReturns(current.CreatedAt);
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hello"));

        var answer = (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, Pressed(EditorIds.Save, First))
        ).ShouldSucceed();

        var save = this._env.Database.Calls.Single(sql => sql.Name == CustomCommandSql.SaveName);
        ModerationFixture.Value(save.Parameters!, "BasedOn").ShouldBe(current.CreatedAt);
        this._env.Journal.Entries.ShouldContain("catalog Forget");
        Update(answer, Components).ShouldBeEmpty();
        answer.Log.IsSome.ShouldBeTrue();
        this.Kept().IsNone.ShouldBeTrue();
        this.SavesCounted.ShouldBe(["updated"]);
    }

    [Fact]
    public async Task Save_OfANewName_CountsAsAdded()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hello"));
        this.SaveReturns(null);

        (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, Pressed(EditorIds.Save, First))
        ).ShouldSucceed();

        this.SavesCounted.ShouldBe(["added"]);
    }

    [Fact]
    public async Task Save_AnUnchangedDraft_ClosesWithNothingWritten()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Command("hello", "Hi"));
        await this.Open();

        var answer = (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, Pressed(EditorIds.Save, First))
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe(SaveDraft<GrimoireRuntime>.NothingToSave);
        this._env.Database.Calls.ShouldBeEmpty();
        this.Kept().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Save_AnInvalidDraft_OnlyRedraws()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hi"));
        await this.Press(
            EditDraft<GrimoireRuntime>.Format,
            Pressed(EditorIds.Format, First, EditorIds.Embed)
        );
        await this.Press(EditDraft<GrimoireRuntime>.ColourSubmit, ColourSubmitted(First, "red"));

        var answer = (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, Pressed(EditorIds.Save, First))
        ).ShouldSucceed();

        Status(answer.ShouldBeOfType<Answer.Update>().Message)
            .ShouldContain(CommandDraft.BadColour);
        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_RefusedByANewerVersion_OffersSaveAnyway_KeepingTheDraft()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hello"));
        this.SaveReturns(CustomCommandFixture.Created, false);

        var answer = (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, Pressed(EditorIds.Save, First))
        ).ShouldSucceed();

        ComponentIds(answer.ShouldBeOfType<Answer.Update>().Message)
            .ShouldContain("cc:save_anyway:token001");
        answer.Log.IsNone.ShouldBeTrue();
        this.Kept().ShouldBeSome().Conflict.IsSome.ShouldBeTrue();
        this._env.Journal.Entries.ShouldNotContain("catalog Forget");
    }

    [Fact]
    public async Task SaveAnyway_WritesWhateverIsNewest()
    {
        await this.Open();
        await this.Press(EditDraft<GrimoireRuntime>.Submit, Submitted(First, "Hello"));
        this.SaveReturns(CustomCommandFixture.Created);

        (
            await this.Press(
                SaveDraft<GrimoireRuntime>.SaveAnyway,
                Pressed(EditorIds.SaveAnyway, First)
            )
        ).ShouldSucceed();

        var save = this._env.Database.Calls.Single(sql => sql.Name == CustomCommandSql.SaveName);
        ModerationFixture.Value(save.Parameters!, "Any").ShouldBe(true);
        this.SavesCounted.ShouldBe(["forced"]);
    }

    [Fact]
    public async Task Cancel_DropsTheDraft()
    {
        await this.Open();

        var answer = (
            await this.Press(
                SessionAnswers<GrimoireRuntime>.Cancel,
                Pressed(EditorIds.Cancel, First)
            )
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe("Nothing was saved.");
        this.Kept().IsNone.ShouldBeTrue();
    }
}
