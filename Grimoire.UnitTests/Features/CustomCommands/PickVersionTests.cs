// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.History;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Features.Moderation;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary><c>/Commands History</c>'s opening and the version picker's menu and buttons.</summary>
public sealed class PickVersionTests
{
    private static readonly DateTimeOffset _v1 = CustomCommandFixture.Created;
    private static readonly DateTimeOffset _v2 = _v1.AddDays(1);
    private static readonly DateTimeOffset _v3 = _v1.AddDays(2);

    private readonly TestEnv _env = new();

    public PickVersionTests()
    {
        CallFixture.Seed(this._env.Discord);
        this._env.Database.Returns(CustomCommandSql.VersionPageName, sql =>
                Versions(ModerationFixture.Value(sql.Parameters!, "UpTo"))
            )
            .Returns(CustomCommandSql.VersionName, sql =>
                toSeq(
                    Rows()
                        .Where(row =>
                            row.CreatedAt
                            == (DateTimeOffset)ModerationFixture.Value(sql.Parameters!, "At")!
                        )
                )
            );
    }

    private static DraftToken First => FakeCommandDrafts.Token(1);

    private Option<EditorSession> Session =>
        this._env.CommandDrafts.Of(CallFixture.Guild, CallFixture.Moderator, First, CallFixture.At);

    private static Seq<CustomCommandSql.CommandRow> Rows() =>
        [Row(_v3, "three"), Row(_v2, "two"), Row(_v1, "one")];

    private static CustomCommandSql.CommandRow Row(DateTimeOffset at, string content) =>
        new()
        {
            Name = CustomCommandFixture.Name("hello"),
            Content = CustomCommandContent.Create(content, ContentLimit.Plain).ShouldSucceed(),
            ModeratorId = 7,
            CreatedAt = at,
        };

    private static Seq<CustomCommandSql.VersionRow> Versions(object? upTo) =>
        toSeq(
                Rows()
                    .Select(
                        (row, index) =>
                            new CustomCommandSql.VersionRow(
                                row.CreatedAt,
                                7,
                                3 - index,
                                3,
                                "Mara",
                                "mara"
                            )
                    )
            )
            .Filter(row => upTo is not int most || row.Number <= most);

    private Task<Fin<Opening>> Open() =>
        this._env.Run(
            OpenPicker<CommandRuntime>.Run(
                new HistoryRequest(Call(), CustomCommandFixture.Name("hello"))
            )
        );

    private Task<Fin<Answer>> Press(
        Func<Interaction, ModeratorCall, Eff<GrimoireRuntime, Answer>> route,
        string action,
        params string[] values
    ) => this._env.Run(route(Pressed(action, First, values), Call()));

    private static string Version(DateTimeOffset at) => new CustomCommandVersion(at).Value;

    [Fact]
    public async Task History_OpensOnTheNewestVersion_WithEveryVersionInTheMenu()
    {
        var opening = (await this.Open()).ShouldSucceed().ShouldBeOfType<Opening.Message>();

        PreviewText(opening.Content).ShouldBe("three");
        Heading(opening.Content).Split('\n')[0].ShouldBe("**!hello · version 3 of 3**");
        var afterDivider = opening
            .Content.Components.SkipWhile(component =>
                component is not DiscordSeparatorComponent { Divider: true }
            )
            .Skip(1)
            .ToList();
        afterDivider[0]
            .ShouldBeOfType<DiscordTextDisplayComponent>()
            .Content.ShouldBe("**Who can use it:** Anyone");
        afterDivider[1]
            .ShouldBeOfType<DiscordTextDisplayComponent>()
            .Content.ShouldBe(VersionPicker.VersionLabel);
        opening
            .Content.Components.OfType<DiscordTextDisplayComponent>()
            .ShouldNotContain(text => text.Content.StartsWith("Saved", StringComparison.Ordinal));
        var components = opening.Content.Components;
        components
            .OfType<DiscordTextDisplayComponent>()
            .Select(text => text.Content)
            .ShouldContain(VersionPicker.VersionLabel);
        components[
            components
                .ToList()
                .FindIndex(component =>
                    component is DiscordTextDisplayComponent text
                    && text.Content == VersionPicker.VersionLabel
                ) + 1
        ]
            .ShouldBeOfType<DiscordActionRowComponent>()
            .Components.Single()
            .CustomId.ShouldBe("cc:pick:token001");
        this.Session.ShouldBeSome().ShouldBeOfType<EditorSession.Browsing>();
    }

    [Fact]
    public async Task History_OfANameWithNoVersions_IsNotFound()
    {
        this._env.Database.Returns<CustomCommandSql.VersionRow>(CustomCommandSql.VersionPageName);

        (await this.Open()).ShouldFail().ShouldBeOfType<NotFound>();
        this.Session.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Pick_PreviewsTheVersion()
    {
        await this.Open();

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v1))
        ).ShouldSucceed();

        Update(answer, PreviewText).ShouldBe("one");
        ((EditorSession.Browsing)this.Session.ShouldBeSome()).Pick.Picked.Number.ShouldBe(1);
    }

    [Fact]
    public async Task Pick_AValueNotOnThePage_ClosesThePicker()
    {
        await this.Open();

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, "12345")
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe("Version not found for command `hello`.");
        this.Session.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Restore_TheCurrentVersion_ClosesWithoutWriting()
    {
        await this.Open();

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Restore, EditorIds.Restore)
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe(PickVersion<GrimoireRuntime>.AlreadyCurrent);
        this._env.Database.Calls.ShouldNotContain(sql => sql.Name == CustomCommandSql.SaveName);
    }

    [Fact]
    public async Task Restore_WritesThePickedVersion_AsTheModerator_BasedOnTheNewestWhenOpened()
    {
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(true, _v3, 0)
        );
        await this.Open();
        await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v1));

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Restore, EditorIds.Restore)
        ).ShouldSucceed();

        var save = this._env.Database.Calls.Single(sql => sql.Name == CustomCommandSql.SaveName);
        ModerationFixture.Value(save.Parameters!, "BasedOn").ShouldBe(_v3);
        ModerationFixture.Value(save.Parameters!, "At").ShouldBe(CallFixture.At);
        ModerationFixture.Value(save.Parameters!, "Content")!.ToString().ShouldBe("one");
        answer.Log.IsSome.ShouldBeTrue();
        this._env.Journal.Entries.ShouldContain("catalog Forget");
        this.Session.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Restore_RefusedByANewerVersion_OffersRestoreAnyway()
    {
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(false, _v3.AddHours(1), 0)
        );
        await this.Open();
        await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v1));

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Restore, EditorIds.Restore)
        ).ShouldSucceed();

        ComponentIds(answer.ShouldBeOfType<Answer.Update>().Message)
            .ShouldContain("cc:restore_anyway:token001");
        answer.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Page_LoadsOlderVersions()
    {
        await this.Open();
        var pick = ((EditorSession.Browsing)this.Session.ShouldBeSome()).Pick;
        this._env.CommandDrafts.Put(
                new EditorSession.Browsing(
                    pick.WithPage(new VersionPage([pick.Page.Entries[0]], 3), CallFixture.At)
                ),
                CallFixture.At
            )
            .Run();

        (
            await this.Press(PickVersion<GrimoireRuntime>.Page, EditorIds.Pick, EditorIds.Older)
        ).ShouldSucceed();

        var load = this._env.Database.Calls.Last(sql =>
            sql.Name == CustomCommandSql.VersionPageName
        );
        ModerationFixture.Value(load.Parameters!, "UpTo").ShouldBe(2);
        ((EditorSession.Browsing)this.Session.ShouldBeSome()).Pick.Page.Entries.Count.ShouldBe(2);
    }

    [Fact]
    public async Task EditThisVersion_TurnsThePickerIntoADraftOfIt()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Rows()[0].ToCommand());
        await this.Open();
        await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v2));

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Edit, EditorIds.EditVersion)
        ).ShouldSucceed();

        Update(answer, PreviewText).ShouldBe("two");
        var draft = ((EditorSession.Editing)this.Session.ShouldBeSome()).Draft;
        draft.OpenedAt.ShouldBe(Some(_v3));
        draft.Changed.ShouldBeTrue();
    }

    [Fact]
    public async Task Cancel_ClosesThePicker()
    {
        await this.Open();

        var answer = (
            await this.Press(SessionAnswers<GrimoireRuntime>.Cancel, EditorIds.Cancel)
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe("Nothing was restored.");
        this.Session.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task AnEditorRoute_OnAPicker_IsExpired()
    {
        await this.Open();

        var answer = (
            await this.Press(SaveDraft<GrimoireRuntime>.Save, EditorIds.Save)
        ).ShouldSucceed();

        Update(answer, Status).ShouldBe(EditDraft<GrimoireRuntime>.Expired);
    }

    private VersionPick Picked => ((EditorSession.Browsing)this.Session.ShouldBeSome()).Pick;

    private void ShowOnly(int entry) =>
        this
            ._env.CommandDrafts.Put(
                new EditorSession.Browsing(
                    this.Picked.WithPage(
                        new VersionPage([this.Picked.Page.Entries[entry]], 3),
                        CallFixture.At
                    )
                ),
                CallFixture.At
            )
            .Run();

    private static DiscordSelectComponent Menu(DiscordInteractionResponseBuilder message) =>
        Components(message).OfType<DiscordSelectComponent>().Single();

    private static IEnumerable<(string Label, bool Disabled)> Buttons(
        DiscordInteractionResponseBuilder message
    ) =>
        Components(message)
            .OfType<DiscordButtonComponent>()
            .Select(button => (button.Label!, button.Disabled));

    [Fact]
    public async Task ThePicker_ListsEveryVersion_DefaultsToTheShownOne_AndCannotRestoreTheCurrent()
    {
        var opening = (await this.Open()).ShouldSucceed().ShouldBeOfType<Opening.Message>();

        var menu = Menu(opening.Content);
        menu.Placeholder.ShouldBe("Pick a version to preview");
        menu.Options.Select(option => (option.Value, option.Default))
            .ShouldBe([(Version(_v3), true), (Version(_v2), false), (Version(_v1), false)]);
        Buttons(opening.Content)
            .ShouldBe([
                ("↩️ Restore this version", true),
                ("✏️ Edit this version", false),
                ("Cancel", false),
            ]);
        Status(opening.Content).ShouldNotEndWith("Restore anyway?");
    }

    [Fact]
    public async Task APartPage_OffersTheOtherVersionsAtItsEnds()
    {
        await this.Open();
        var pick = this.Picked;

        Menu(
            VersionPicker.Of(
                pick.WithPage(new VersionPage([pick.Page.Entries[2]], 3), CallFixture.At)
            )
        )
            .Options.Select(option => (option.Label, option.Value))
            .First()
            .ShouldBe(("Newer versions…", EditorIds.Newer));
        Menu(
            VersionPicker.Of(
                pick.WithPage(new VersionPage([pick.Page.Entries[0]], 3), CallFixture.At)
            )
        )
            .Options.Select(option => (option.Label, option.Value))
            .Last()
            .ShouldBe(("Older versions…", EditorIds.Older));
    }

    [Fact]
    public async Task Page_LoadsNewerVersions()
    {
        await this.Open();
        this.ShowOnly(2);

        (
            await this.Press(PickVersion<GrimoireRuntime>.Page, EditorIds.Pick, EditorIds.Newer)
        ).ShouldSucceed();

        var load = this._env.Database.Calls.Last(sql =>
            sql.Name == CustomCommandSql.VersionPageName
        );
        ModerationFixture.Value(load.Parameters!, "UpTo").ShouldBe(3);
    }

    [Fact]
    public async Task Page_WithNothingLeft_ClosesThePicker()
    {
        await this.Open();
        this.ShowOnly(0);
        this._env.Database.Returns<CustomCommandSql.VersionRow>(CustomCommandSql.VersionPageName);

        (
            await this.Press(PickVersion<GrimoireRuntime>.Page, EditorIds.Pick, EditorIds.Older)
        ).ShouldSucceed();

        this.Session.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task ARefusedRestore_SaysWhoChangedIt_AndOffersOnlyRestoreAnyway()
    {
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(false, _v3.AddHours(1), 0)
        );
        await this.Open();
        await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v1));

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Restore, EditorIds.Restore)
        ).ShouldSucceed();

        Update(answer, Status)
            .ShouldBe(
                $"Someone else changed !hello <t:{_v3.AddHours(1).ToUnixTimeSeconds()}:R>. Restore anyway?"
            );
        Update(answer, Buttons)
            .Select(button => button.Label)
            .ShouldBe(["Restore anyway", "✏️ Edit this version", "Cancel"]);
        this._env.Telemetry.Counts.Select(count =>
                count.Tags.Find(CustomCommandTelemetry.CustomCommandSave)
            )
            .ShouldBe([Some((object)"changed")]);
    }

    [Fact]
    public async Task ARestore_ClosesOnTheRestoredVersion_AndLogsIt()
    {
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(true, _v3, 0)
        );
        await this.Open();
        await this.Press(PickVersion<GrimoireRuntime>.Pick, EditorIds.Pick, Version(_v1));

        var answer = (
            await this.Press(PickVersion<GrimoireRuntime>.Restore, EditorIds.Restore)
        ).ShouldSucceed();

        Update(answer, Status)
            .ShouldBe($"✅ Restored !hello to version 1 (<t:{_v1.ToUnixTimeSeconds()}:D>).");
        answer
            .Log.ShouldBeSome()
            .Message.Embeds.ShouldHaveSingleItem()
            .Description.ShouldBe(
                $"<@{CallFixture.Moderator}> reverted command `hello` to the version from <t:{_v1.ToUnixTimeSeconds()}:f>."
            );
        this._env.Telemetry.Counts.Select(count =>
                count.Tags.Find(CustomCommandTelemetry.CustomCommandSave)
            )
            .ShouldBe([Some((object)"restored")]);
    }

    [Fact]
    public async Task RestoreAnyway_WritesWhateverIsNewest_AndCountsAsForced()
    {
        this._env.Database.Returns(
            CustomCommandSql.SaveName,
            new CustomCommandSql.Saving(true, _v3, 0)
        );
        await this.Open();

        (
            await this.Press(PickVersion<GrimoireRuntime>.RestoreAnyway, EditorIds.RestoreAnyway)
        ).ShouldSucceed();

        var save = this._env.Database.Calls.Single(sql => sql.Name == CustomCommandSql.SaveName);
        ModerationFixture.Value(save.Parameters!, "Any").ShouldBe(true);
        ModerationFixture.Value(save.Parameters!, "BasedOn").ShouldBeNull();
        this._env.Telemetry.Counts.Select(count =>
                count.Tags.Find(CustomCommandTelemetry.CustomCommandSave)
            )
            .ShouldBe([Some((object)"forced")]);
    }
}
