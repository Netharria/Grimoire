// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     The editor's message and modal, and the lines the version picker shares with it. Pure: each is built from the
///     draft alone.
/// </summary>
public static class EditorView
{
    /// <summary>Discord's limit on a select menu entry's label.</summary>
    public const int MaxLabelLength = 100;

    /// <summary>Discord's limit on the text of all a component message's text displays together.</summary>
    public const int MaxPanelText = 4000;

    /// <summary>
    ///     A component message: "Editing !name" and whether it changed, what the placeholders show, the command as
    ///     members would see it, a divider, the format menu and the two role menus, each under its label, any problems,
    ///     and the buttons. The preview never pings.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Of(CommandDraft draft) =>
        Panel(
            Some(
                Heading(
                    $"**Editing !{draft.Name}** · {(draft.Changed ? "unsaved changes" : "no changes")}"
                )
            ),
            Preview(draft),
            None,
            [
                new LabelledMenu(
                    FormatLabel,
                    new DiscordSelectComponent(
                        Id(EditorIds.Format, draft),
                        "Plain message or embed",
                        [
                            new DiscordSelectComponentOption(
                                "Plain message",
                                EditorIds.Plain,
                                isDefault: draft.Format is DraftFormat.Plain
                            ),
                            new DiscordSelectComponentOption(
                                "Embed",
                                EditorIds.Embed,
                                isDefault: draft.Format is DraftFormat.Embed
                            ),
                        ]
                    )
                ),
                new LabelledMenu(
                    AllowLabel,
                    RoleMenu(
                        EditorIds.Allow,
                        draft,
                        "No roles: anyone may use it",
                        draft.Access.Allow
                    )
                ),
                new LabelledMenu(
                    DenyLabel,
                    RoleMenu(EditorIds.Deny, draft, "No roles", draft.Access.Deny)
                ),
            ],
            Status(draft),
            Some(new DiscordActionRowComponent(Buttons(draft)))
        );

    /// <summary>
    ///     A message's heading, above the preview: <paramref name="title" />, then the preview's label.
    /// </summary>
    [Pure]
    public static string Heading(string title) => $"{title}\n{Placeholders}";

    /// <summary>
    ///     The line just above a preview: where the preview starts, and what the sample fills the placeholders with.
    /// </summary>
    public const string Placeholders =
        "-# **Preview** · how members will see it. `%Mention` shows you, `%Message` shows *your message here*.";

    /// <summary>The command as members would see it, with the moderator as the sample mention.</summary>
    [Pure]
    public static BuiltMessage Preview(LearnedCommand command, UserId moderator, GuildId guild) =>
        CommandMessage.Build(command, CommandMessage.Sample(moderator), guild);

    private static BuiltMessage Preview(CommandDraft draft) =>
        CommandMessage.Build(
            draft.Text,
            draft.Shown,
            CommandMessage.Sample(draft.Editor),
            draft.Guild
        );

    public const string FormatLabel = "**Message type**";
    public const string AllowLabel = "**Must have one of these roles**";

    [Pure]
    public static string Id(string action, DraftToken token) => EditorIds.Of(action, token);

    private static string Id(string action, CommandDraft draft) => Id(action, draft.Token);

    /// <summary>
    ///     A component message, top to bottom: <paramref name="heading" /> and the preview (when there is a heading,
    ///     or the preview shows something), a divider and <paramref name="details" />, each of
    ///     <paramref name="menus" /> under its label and a space after them, <paramref name="status" /> as text when
    ///     there is any, and <paramref name="buttons" />. The preview is cut to fit Discord's limit on the message's
    ///     text, and never pings.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Panel(
        Option<string> heading,
        BuiltMessage preview,
        Option<string> details,
        Seq<LabelledMenu> menus,
        string status,
        Option<DiscordActionRowComponent> buttons
    )
    {
        var builder = new DiscordInteractionResponseBuilder().EnableV2Components().AddMentions([]);
        var shown = heading.IsSome || preview is not BuiltMessage.Empty;
        if (shown)
        {
            if (heading.Case is string text)
                builder.AddTextDisplayComponent(text);
            var room = Math.Max(
                MaxPanelText
                    - status.Length
                    - heading.Map(text => text.Length).IfNone(0)
                    - details.Map(text => text.Length).IfNone(0)
                    - menus.Sum(menu => menu.Label.Length),
                1
            );
            builder = PreviewOf(builder, preview, room)
                .AddSeparatorComponent(
                    new DiscordSeparatorComponent(true, DiscordSeparatorSpacing.Large)
                );
            if (details.Case is string about)
                builder.AddTextDisplayComponent(about);
        }

        builder = menus.Fold(builder, (current, menu) =>
            current
                .AddTextDisplayComponent(menu.Label)
                .AddActionRowComponent(new DiscordActionRowComponent([menu.Menu]))
        );
        if (!menus.IsEmpty)
            builder.AddSeparatorComponent(new DiscordSeparatorComponent());
        if (!string.IsNullOrEmpty(status))
            builder.AddTextDisplayComponent(status);
        return buttons.Match(row => builder.AddActionRowComponent(row), () => builder);
    }

    private static DiscordRoleSelectComponent RoleMenu(
        string action,
        CommandDraft draft,
        string placeholder,
        LanguageExt.HashSet<RoleId> roles
    ) =>
        new DiscordRoleSelectComponent(
            Id(action, draft),
            placeholder,
            minOptions: 0,
            maxOptions: 25
        ).AddDefaultRoles(roles.OrderBy(role => role.Value).Select(role => role.Value));

    public const string DenyLabel =
        "**Must not have any of these roles**\n-# These take precedence: a member with one can't use it, even with a "
        + "role above.";

    private static string Status(CommandDraft draft) => string.Join('\n', StatusLines(draft));

    /// <summary>The modal for the text, filled with the draft's.</summary>
    [Pure]
    public static DiscordModalBuilder Modal(CommandDraft draft) =>
        new DiscordModalBuilder()
            .WithTitle(draft.Current.IsSome ? $"Edit !{draft.Name}" : $"New command !{draft.Name}")
            .WithCustomId(Id(EditorIds.Submit, draft))
            .AddTextInput(
                new DiscordTextInputComponent(
                    TextField,
                    value: Filled(draft.Text),
                    required: true,
                    style: DiscordTextInputStyle.Paragraph,
                    min_length: 1,
                    max_length: CustomCommandContent.EmbedMaxLength
                ),
                "What the command says"
            )
            .AddTextDisplay(
                "%mention is filled with who you name, %message with the rest of the line."
            );

    public const string TextField = "text";
    public const string ColourField = "colour";

    private static string? Filled(string value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>The modal for the embed colour, filled with the draft's.</summary>
    [Pure]
    public static DiscordModalBuilder ColourModal(CommandDraft draft) =>
        new DiscordModalBuilder()
            .WithTitle($"Embed colour for !{draft.Name}")
            .WithCustomId(Id(EditorIds.ColourSubmit, draft))
            .AddTextInput(
                new DiscordTextInputComponent(
                    ColourField,
                    "e.g. #9B59B6",
                    Filled(draft.Colour),
                    false,
                    DiscordTextInputStyle.Short,
                    0,
                    7
                ),
                "Embed colour (hex colour code)"
            )
            .AddTextDisplay(ColourHelp);

    /// <summary>The colour modal's note on what to type.</summary>
    public const string ColourHelp =
        "A hex colour code: 6 digits from 0–9 and A–F, with or without #, such as #9B59B6. Leave it empty for the "
        + "default colour.";

    /// <summary>The editor closed after a save: the command as saved, and where members find it.</summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Saved(
        LearnedCommand command,
        UserId moderator,
        GuildId guild
    ) =>
        Closed(
            Preview(command, moderator, guild),
            $"✅ Saved !{command.Name}. Members can use it with `!{command.Name}` or `/command {command.Name}`."
        );

    /// <summary>An editor or picker closed with only <paramref name="text" /> left.</summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Closed(string text) =>
        Closed(new BuiltMessage.Empty(), text);

    /// <summary>
    ///     A message closed: its preview and a divider, when it shows something, then <paramref name="text" />, with
    ///     no menus or buttons.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Closed(BuiltMessage preview, string text) =>
        Panel(None, preview, None, [], text, None);

    /// <summary>
    ///     A modal submitted after its draft expired: the sentence, and the text typed, in a code block.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder ExpiredWith(string sentence, string typed) =>
        string.IsNullOrWhiteSpace(typed)
            ? Closed(sentence)
            : Closed(
                $"{sentence} What you typed:\n```\n"
                    + CommandMessage.Truncate(
                        typed.Replace("```", "`\u200b``", StringComparison.Ordinal),
                        3800
                    )
                    + "\n```"
            );

    /// <summary>
    ///     "Anyone", "Must have @A" or "Must have one of @A, @B", "Must not have @M" or "Must not have any of @M, @N",
    ///     and both: "Must have one of @A, @B, but not @M" or "…, but none of @M, @N".
    /// </summary>
    [Pure]
    public static string WhoMayUse(CommandAccess access) =>
        (access.Allow.IsEmpty, access.Deny.IsEmpty) switch
        {
            (true, true) => "Anyone",
            (false, true) => $"Must have {OneOf(access.Allow)}",
            (true, false) => $"Must not have {AnyOf(access.Deny)}",
            _ =>
                $"Must have {OneOf(access.Allow)}, but {(access.Deny.Count == 1 ? "not" : "none of")} "
                    + Roles(access.Deny),
        };

    private static IEnumerable<string> StatusLines(CommandDraft draft)
    {
        foreach (var problem in draft.Problems)
            yield return $"⚠️ {problem}";
        if (draft.Conflict.Case is SaveConflict conflict)
            yield return $"{conflict.Sentence(draft.Name)} Save anyway?";
    }

    private static IEnumerable<DiscordButtonComponent> Buttons(CommandDraft draft)
    {
        yield return new DiscordButtonComponent(
            DiscordButtonStyle.Primary,
            Id(EditorIds.Edit, draft),
            "✏️ Edit text"
        );
        if (draft.Format is DraftFormat.Embed)
            yield return new DiscordButtonComponent(
                DiscordButtonStyle.Primary,
                Id(EditorIds.Colour, draft),
                "🎨 Embed colour"
            );
        yield return draft.Conflict.IsSome
            ? new DiscordButtonComponent(
                DiscordButtonStyle.Danger,
                Id(EditorIds.SaveAnyway, draft),
                "Save anyway",
                !draft.Problems.IsEmpty
            )
            : new DiscordButtonComponent(
                DiscordButtonStyle.Success,
                Id(EditorIds.Save, draft),
                "💾 Save",
                !draft.Problems.IsEmpty
            );
        yield return new DiscordButtonComponent(
            DiscordButtonStyle.Secondary,
            Id(EditorIds.Cancel, draft),
            "Cancel"
        );
    }

    private static string OneOf(LanguageExt.HashSet<RoleId> roles) =>
        roles.Count == 1 ? Roles(roles) : $"one of {Roles(roles)}";

    private static string Roles(LanguageExt.HashSet<RoleId> roles) =>
        string.Join(", ", roles.OrderBy(role => role.Value).Select(role => $"<@&{role.Value}>"));

    private static string AnyOf(LanguageExt.HashSet<RoleId> roles) =>
        roles.Count == 1 ? Roles(roles) : $"any of {Roles(roles)}";

    private static DiscordInteractionResponseBuilder PreviewOf(
        DiscordInteractionResponseBuilder builder,
        BuiltMessage preview,
        int room
    ) =>
        preview switch
        {
            BuiltMessage.Text(var content, _) => builder.AddTextDisplayComponent(
                CommandMessage.Truncate(content, room)
            ),
            BuiltMessage.Embed(var description, var colour, _) => builder.AddContainerComponent(
                new DiscordContainerComponent(
                    [new DiscordTextDisplayComponent(CommandMessage.Truncate(description, room))],
                    color: colour.Match(
                        value => CustomCommandEmbeds.Colour(value),
                        () => (DiscordColor?)null
                    )
                )
            ),
            BuiltMessage.Empty => builder.AddTextDisplayComponent(NothingToShow),
        };

    /// <summary>What a preview of a command that shows nothing says.</summary>
    public const string NothingToShow = "-# *Nothing to show.*";
}

/// <summary>A menu of the editor or the picker, and the line of text shown above it.</summary>
public sealed record LabelledMenu(string Label, DiscordComponent Menu);

/// <summary>The custom ids of the editor's and the version picker's components: <c>cc:action:token</c>.</summary>
public static class EditorIds
{
    public const string Edit = "edit";
    public const string Submit = "submit";
    public const string Format = "format";
    public const string Colour = "colour";
    public const string ColourSubmit = "colour_submit";
    public const string Allow = "allow";
    public const string Deny = "deny";
    public const string Save = "save";
    public const string SaveAnyway = "save_anyway";
    public const string Cancel = "cancel";
    public const string Pick = "pick";
    public const string Page = "page";
    public const string Restore = "restore";
    public const string RestoreAnyway = "restore_anyway";
    public const string EditVersion = "edit_version";
    public const string Open = "open";
    public const string History = "history";

    /// <summary>The format menu's values.</summary>
    public const string Plain = "plain";

    public const string Embed = "embed";

    /// <summary>The version menu's page entries.</summary>
    public const string Older = "older";

    public const string Newer = "newer";

    [Pure]
    public static string Of(string action, DraftToken token) =>
        new InteractionId(Feature, action, token.Value).ToString();

    public const string Feature = "cc";
}
