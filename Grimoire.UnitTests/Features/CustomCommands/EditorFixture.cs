// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>Moderator calls, drafts and interactions for the editor's and the version picker's tests.</summary>
internal static class EditorFixture
{
    public static readonly RoleId Members = new(500);
    public static readonly RoleId Muted = new(501);

    public static ModeratorCall Call(TimeSpan? after = null) =>
        ModeratorCall
            .Of(
                CallFixture.Slash("Commands Learn") with
                {
                    CreatedAt = CallFixture.At + (after ?? TimeSpan.Zero),
                },
                CallFixture.Call()
            )
            .ShouldSucceed();

    public static LearnedCommand Command(
        string name,
        string content,
        CommandFormat? format = null,
        CommandAccess? access = null,
        DateTimeOffset? createdAt = null
    ) =>
        new(
            CustomCommandFixture.Name(name),
            format ?? CommandFormat.PlainText,
            CustomCommandContent
                .Create(
                    content,
                    format is CommandFormat.Embed ? ContentLimit.Embed : ContentLimit.Plain
                )
                .ShouldSucceed(),
            access ?? CommandAccess.Everyone,
            new ModerationActor.Moderator(new ModeratorId(7UL)),
            createdAt ?? CustomCommandFixture.Created
        );

    public static CommandDraft Draft(
        Option<LearnedCommand> current = default,
        string name = "hello"
    ) =>
        CommandDraft.New(
            FakeCommandDrafts.Token(1),
            Call(),
            CustomCommandFixture.Name(name),
            current,
            _ => true
        );

    public static CommandDraft Draft(
        string text,
        string colour = "",
        DraftFormat format = DraftFormat.Plain
    ) =>
        Draft()
            .Apply(new DraftChange.Text(text), CallFixture.At)
            .Apply(new DraftChange.Colour(colour), CallFixture.At)
            .Apply(new DraftChange.Format(format), CallFixture.At);

    public static Interaction Pressed(string action, DraftToken token, params string[] values) =>
        new(
            CallFixture.Slash($"interaction {action}") with
            {
                Permissions = DiscordPermissions.All,
            },
            new InteractionId(EditorIds.Feature, action, token.Value),
            InteractionSource.Component,
            true,
            toSeq(values),
            [],
            Some(CallFixture.TheModerator)
        );

    public static Interaction Submitted(DraftToken token, string text, bool onMessage = true) =>
        new(
            CallFixture.Slash("interaction submit") with
            {
                Permissions = DiscordPermissions.All,
            },
            new InteractionId(EditorIds.Feature, EditorIds.Submit, token.Value),
            InteractionSource.Modal,
            onMessage,
            [],
            HashMap((EditorView.TextField, text)),
            Some(CallFixture.TheModerator)
        );

    public static Interaction ColourSubmitted(DraftToken token, string colour) =>
        new(
            CallFixture.Slash("interaction colour_submit") with
            {
                Permissions = DiscordPermissions.All,
            },
            new InteractionId(EditorIds.Feature, EditorIds.ColourSubmit, token.Value),
            InteractionSource.Modal,
            true,
            [],
            HashMap((EditorView.ColourField, colour)),
            Some(CallFixture.TheModerator)
        );

    public static IEnumerable<DiscordComponent> Components(
        DiscordInteractionResponseBuilder message
    ) => message.Components.OfType<DiscordActionRowComponent>().SelectMany(row => row.Components);

    public static IReadOnlyList<string?> ComponentIds(DiscordInteractionResponseBuilder message) =>
        [.. Components(message).Select(component => component.CustomId)];

    /// <summary>The first line of text: the title and what the placeholders show.</summary>
    public static string Heading(DiscordInteractionResponseBuilder message) =>
        message.Components[0].ShouldBeOfType<DiscordTextDisplayComponent>().Content;

    /// <summary>The last line of text: the status above the buttons, or a closed message's outcome.</summary>
    public static string Status(DiscordInteractionResponseBuilder message) =>
        message.Components.OfType<DiscordTextDisplayComponent>().Last().Content;

    /// <summary>The preview: the component above the divider, after a heading if there is one.</summary>
    public static DiscordComponent Preview(DiscordInteractionResponseBuilder message) =>
        message
            .Components.TakeWhile(component => component is not DiscordSeparatorComponent)
            .Last();

    /// <summary>The preview's text, whether shown as text or in an embed's box.</summary>
    public static string PreviewText(DiscordInteractionResponseBuilder message) =>
        Preview(message) switch
        {
            DiscordContainerComponent box => box
                .Components.OfType<DiscordTextDisplayComponent>()
                .Single()
                .Content,
            DiscordTextDisplayComponent text => text.Content,
            var other => throw new InvalidOperationException($"No preview: {other.GetType().Name}"),
        };

    /// <summary>Whether the message has a divider: whether it shows a preview.</summary>
    public static bool HasPreview(DiscordInteractionResponseBuilder message) =>
        message.Components.OfType<DiscordSeparatorComponent>().Any(separator => separator.Divider);

    public static T Update<T>(Answer answer, Func<DiscordInteractionResponseBuilder, T> read) =>
        read(answer.ShouldBeOfType<Answer.Update>().Message);
}
