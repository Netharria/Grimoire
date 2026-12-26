// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.UnitTests.Functional.Fakes;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The editor's message and modal: rows, custom ids, defaults, status lines and prefills.</summary>
public sealed class EditorViewTests
{
    private static readonly DateTimeOffset _later = CallFixture.At.AddMinutes(1);

    private static T Component<T>(DiscordInteractionResponseBuilder message, string action)
        where T : DiscordComponent =>
        Components(message)
            .OfType<T>()
            .Single(component => component.CustomId == $"cc:{action}:token001");

    private static string StatusText(CommandDraft draft) => Status(EditorView.Of(draft));

    [Fact]
    public void TheEditor_IsAComponentMessage_PreviewDividerMenusStatusButtons()
    {
        var message = EditorView.Of(Draft("Hi"));

        message.Flags.HasFlag(DiscordMessageFlags.IsComponentsV2).ShouldBeTrue();
        message
            .Components.Select(component => component.GetType().Name)
            .ShouldBe([
                nameof(DiscordTextDisplayComponent),
                nameof(DiscordTextDisplayComponent),
                nameof(DiscordSeparatorComponent),
                nameof(DiscordTextDisplayComponent),
                nameof(DiscordActionRowComponent),
                nameof(DiscordTextDisplayComponent),
                nameof(DiscordActionRowComponent),
                nameof(DiscordTextDisplayComponent),
                nameof(DiscordActionRowComponent),
                nameof(DiscordSeparatorComponent),
                nameof(DiscordActionRowComponent),
            ]);
        message
            .Components.OfType<DiscordSeparatorComponent>()
            .Select(separator => separator.Divider)
            .ShouldBe([true, false]);
        message.Components.OfType<DiscordContainerComponent>().ShouldBeEmpty();
        ComponentIds(message)
            .ShouldBe([
                "cc:format:token001",
                "cc:allow:token001",
                "cc:deny:token001",
                "cc:edit:token001",
                "cc:save:token001",
                "cc:cancel:token001",
            ]);
    }

    [Fact]
    public void TheColourButton_ShowsOnlyForAnEmbed()
    {
        ComponentIds(EditorView.Of(Draft("Hi", format: DraftFormat.Embed)))
            .ShouldBe([
                "cc:format:token001",
                "cc:allow:token001",
                "cc:deny:token001",
                "cc:edit:token001",
                "cc:colour:token001",
                "cc:save:token001",
                "cc:cancel:token001",
            ]);
        ComponentIds(EditorView.Of(Draft("Hi"))).ShouldNotContain("cc:colour:token001");
    }

    [Fact]
    public void TheColourModal_HasOnlyTheColour_FilledWithTheDrafts()
    {
        var modal = EditorView.ColourModal(Draft("Hi", "ff00aa", DraftFormat.Embed));

        modal.Title.ShouldBe("Embed colour for !hello");
        modal.CustomId.ShouldBe("cc:colour_submit:token001");
        var input = modal
            .Components.OfType<DiscordLabelComponent>()
            .Select(label => label.Component)
            .OfType<DiscordTextInputComponent>()
            .ShouldHaveSingleItem();
        input.CustomId.ShouldBe(EditorView.ColourField);
        modal
            .Components.OfType<DiscordLabelComponent>()
            .Single()
            .Label.ShouldBe("Embed colour (hex colour code)");
        modal
            .Components.OfType<DiscordTextDisplayComponent>()
            .Single()
            .Content.ShouldBe(EditorView.ColourHelp);
        input.Value.ShouldBe("ff00aa");
        input.Required.ShouldBeFalse();
    }

    [Fact]
    public void EachMenu_HasItsLabelAboveIt_ThatStaysWhenRolesArePicked()
    {
        var message = EditorView.Of(Draft("Hi").Apply(new DraftChange.Allow([Members]), _later));

        var labels = message
            .Components.Zip(message.Components.Skip(1))
            .Where(pair =>
                pair.Second is DiscordActionRowComponent row
                && row.Components is [not DiscordButtonComponent]
            )
            .Select(pair => pair.First.ShouldBeOfType<DiscordTextDisplayComponent>().Content);
        labels.ShouldBe([EditorView.FormatLabel, EditorView.AllowLabel, EditorView.DenyLabel]);
    }

    [Fact]
    public void ThePreview_IsUnderTheTitle_WithTheModeratorAsTheMention_PingingNobody()
    {
        var message = EditorView.Of(Draft("Hi %Mention: %Message"));

        Heading(message)
            .ShouldBe(
                "**Editing !hello** · unsaved changes\n"
                    + "-# **Preview** · how members will see it. `%Mention` shows you, `%Message` "
                    + "shows *your message here*."
            );
        PreviewText(message).ShouldBe($"Hi <@{CallFixture.Moderator.Value}>: *your message here*");
        message.Mentions.ShouldBeEmpty();
    }

    [Fact]
    public void AnEmbedDraft_IsPreviewedInABoxOfItsColour()
    {
        var message = EditorView.Of(Draft("Be nice", "ff0000", DraftFormat.Embed));

        var box = Preview(message).ShouldBeOfType<DiscordContainerComponent>();
        PreviewText(message).ShouldBe("Be nice");
        box.Color.ShouldBe(new DiscordColor(0xFF0000));
    }

    [Fact]
    public void AnEmbedWithNoColour_IsABoxWithNoColour() =>
        Preview(EditorView.Of(Draft("Be nice", format: DraftFormat.Embed)))
            .ShouldBeOfType<DiscordContainerComponent>()
            .Color.ShouldBeNull();

    [Fact]
    public void TextThatShowsNothing_SaysSo() =>
        PreviewText(EditorView.Of(Draft("  "))).ShouldBe(EditorView.NothingToShow);

    [Fact]
    public void ALongPreview_IsCut_SoTheMessagesTextFitsDiscordsLimit()
    {
        var message = EditorView.Of(Draft(new string('a', 4000), format: DraftFormat.Embed));

        var total =
            message
                .Components.OfType<DiscordTextDisplayComponent>()
                .Sum(text => text.Content.Length)
            + message
                .Components.OfType<DiscordContainerComponent>()
                .SelectMany(box => box.Components.OfType<DiscordTextDisplayComponent>())
                .Sum(text => text.Content.Length);
        total.ShouldBe(EditorView.MaxPanelText);
        PreviewText(message).ShouldEndWith("…");
    }

    [Fact]
    public void TheFormatMenu_DefaultsToTheDraftsFormat()
    {
        var options = Component<DiscordSelectComponent>(
            EditorView.Of(Draft("Hi", format: DraftFormat.Embed)),
            EditorIds.Format
        ).Options;

        options
            .Select(option => (option.Value, option.Default))
            .ShouldBe([(EditorIds.Plain, false), (EditorIds.Embed, true)]);
    }

    [Fact]
    public void TheRoleMenus_DefaultToTheDraftsRoles_AndMayBeCleared()
    {
        var message = EditorView.Of(
            Draft("Hi")
                .Apply(new DraftChange.Allow([Members]), _later)
                .Apply(new DraftChange.Deny([Muted]), _later)
        );

        var allow = Component<DiscordRoleSelectComponent>(message, EditorIds.Allow);
        allow.DefaultValues.Select(value => value.Id).ShouldBe([Members.Value]);
        allow.MinimumSelectedValues.ShouldBe(0);
        allow.MaximumSelectedValues.ShouldBe(25);
        Component<DiscordRoleSelectComponent>(message, EditorIds.Deny)
            .DefaultValues.Select(value => value.Id)
            .ShouldBe([Muted.Value]);
    }

    [Fact]
    public void Save_IsOffWhileTheDraftHasProblems()
    {
        Component<DiscordButtonComponent>(EditorView.Of(Draft("Hi")), EditorIds.Save)
            .Disabled.ShouldBeFalse();
        Component<DiscordButtonComponent>(EditorView.Of(Draft("  ")), EditorIds.Save)
            .Disabled.ShouldBeTrue();
    }

    [Fact]
    public void ARefusedSave_TurnsSaveIntoSaveAnyway_AndSaysWhy()
    {
        var draft = Draft("Hi")
            .WithConflict(new SaveConflict(Some(CustomCommandFixture.Created)), _later);
        var message = EditorView.Of(draft);

        var button = Component<DiscordButtonComponent>(message, EditorIds.SaveAnyway);
        button.Style.ShouldBe(DiscordButtonStyle.Danger);
        ComponentIds(message).ShouldNotContain("cc:save:token001");
        StatusText(draft).ShouldEndWith("Save anyway?");
    }

    [Theory]
    [InlineData(0, 0, "Anyone")]
    [InlineData(1, 0, "Must have <@&500>")]
    [InlineData(2, 0, "Must have one of <@&500>, <@&502>")]
    [InlineData(0, 1, "Must not have <@&501>")]
    [InlineData(0, 2, "Must not have any of <@&501>, <@&503>")]
    [InlineData(1, 1, "Must have <@&500>, but not <@&501>")]
    [InlineData(2, 2, "Must have one of <@&500>, <@&502>, but none of <@&501>, <@&503>")]
    public void WhoMayUse_ReadsBothLists(int allow, int deny, string expected) =>
        EditorView
            .WhoMayUse(
                new CommandAccess(
                    toHashSet(new[] { Members, new RoleId(502) }.Take(allow)),
                    toHashSet(new[] { Muted, new RoleId(503) }.Take(deny))
                )
            )
            .ShouldBe(expected);

    [Fact]
    public void TheStatus_IsOnlyTheProblems_AboveTheButtons()
    {
        var message = EditorView.Of(Draft("Hi", "red", DraftFormat.Embed));

        Status(message).ShouldBe($"⚠️ {CommandDraft.BadColour}");
        message.Components[^2].ShouldBeOfType<DiscordTextDisplayComponent>();
    }

    [Fact]
    public void WithNoProblems_ThereIsNoStatus() =>
        EditorView
            .Of(Draft("Hi"))
            .Components.OfType<DiscordTextDisplayComponent>()
            .Select(text => text.Content)
            .ShouldNotContain(text =>
                text.StartsWith("Format", StringComparison.Ordinal)
                || text.StartsWith("Who can use", StringComparison.Ordinal)
            );

    [Fact]
    public void TheDenyLabel_SaysItTakesPrecedence() =>
        EditorView.DenyLabel.ShouldContain("These take precedence");

    [Fact]
    public void TheTitle_SaysWhetherAnythingChanged()
    {
        var current = Command("hello", "Hi");

        Heading(EditorView.Of(Draft(Some(current))))
            .Split('\n')[0]
            .ShouldBe("**Editing !hello** · no changes");
        Heading(EditorView.Of(Draft(Some(current)).Apply(new DraftChange.Text("Hey"), _later)))
            .Split('\n')[0]
            .ShouldBe("**Editing !hello** · unsaved changes");
    }

    [Fact]
    public void TheModal_IsFilledWithTheDraft_AndNamesTheCommand()
    {
        var modal = EditorView.Modal(Draft(Some(Command("hello", "Hi there"))));

        modal.Title.ShouldBe("Edit !hello");
        modal.CustomId.ShouldBe("cc:submit:token001");
        var inputs = modal
            .Components.OfType<DiscordLabelComponent>()
            .Select(label => label.Component)
            .OfType<DiscordTextInputComponent>()
            .ToList();
        inputs.Select(input => input.CustomId).ShouldBe([EditorView.TextField]);
        inputs[0].Value.ShouldBe("Hi there");
        inputs[0].Style.ShouldBe(DiscordTextInputStyle.Paragraph);
        inputs[0].MaximumLength.ShouldBe(CustomCommandContent.EmbedMaxLength);
    }

    [Fact]
    public void ANewNamesModal_SaysNew_AndStartsEmpty()
    {
        var modal = EditorView.Modal(Draft());

        modal.Title.ShouldBe("New command !hello");
        modal
            .Components.OfType<DiscordLabelComponent>()
            .Select(label => label.Component)
            .OfType<DiscordTextInputComponent>()
            .First()
            .Value.ShouldBeNull();
    }

    [Fact]
    public void AClosedMessage_IsOnlyItsOutcome()
    {
        var closed = EditorView.Closed("Nothing was saved.");

        closed.Flags.HasFlag(DiscordMessageFlags.IsComponentsV2).ShouldBeTrue();
        closed.Components.ShouldHaveSingleItem().ShouldBeOfType<DiscordTextDisplayComponent>();
        Status(closed).ShouldBe("Nothing was saved.");
    }

    [Fact]
    public void ASavedMessage_ShowsTheCommand_OverADivider_AndTheOutcome()
    {
        var saved = EditorView.Saved(
            Command("hello", "Hi"),
            CallFixture.Moderator,
            CallFixture.Guild
        );

        HasPreview(saved).ShouldBeTrue();
        PreviewText(saved).ShouldBe("Hi");
        Components(saved).ShouldBeEmpty();
        Status(saved).ShouldStartWith("✅ Saved !hello.");
    }

    [Fact]
    public void AnExpiredModal_HandsTheTypedTextBack_WithoutClosingItsCodeBlock()
    {
        var closed = EditorView.ExpiredWith("Expired.", "a ``` b");

        var text = Status(closed);
        text.ShouldStartWith("Expired. What you typed:\n```\n");
        text.ShouldEndWith("\n```");
        text.Split("```").Length.ShouldBe(3);
    }
}
