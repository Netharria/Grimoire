// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;

namespace Grimoire.Features.CustomCommands.History;

/// <summary>The version picker's message. Pure.</summary>
public static class VersionPicker
{
    /// <summary>
    ///     A component message: "!name · version N of M", what the placeholders show, the picked version as members
    ///     would see it, a divider, who can use it, the version menu under its label, a refused restore's question,
    ///     and the Restore, Edit and Cancel buttons. Restore is off while the current version is picked.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Of(VersionPick pick) =>
        EditorView.Panel(
            Some(
                EditorView.Heading(
                    $"**!{pick.Name} · version {pick.Picked.Number} of {pick.Page.Total}**"
                )
            ),
            EditorView.Preview(pick.Picked.Command, pick.Editor, pick.Guild),
            Some($"**Who can use it:** {EditorView.WhoMayUse(pick.Picked.Command.Access)}"),
            [
                new LabelledMenu(
                    VersionLabel,
                    new DiscordSelectComponent(
                        EditorView.Id(EditorIds.Pick, pick.Token),
                        "Pick a version to preview",
                        Entries(pick)
                    )
                ),
            ],
            Status(pick),
            Some(new DiscordActionRowComponent(Buttons(pick)))
        );

    public const string VersionLabel = "**Version** · newest first";

    private static string Status(VersionPick pick) =>
        pick.Conflict.Case is SaveConflict conflict
            ? $"{conflict.Sentence(pick.Name)} Restore anyway?"
            : string.Empty;

    /// <summary>The picker closed after a restore: the command as restored.</summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Restored(
        VersionPick pick,
        LearnedCommand restored
    ) =>
        EditorView.Closed(
            EditorView.Preview(restored, pick.Editor, pick.Guild),
            $"✅ Restored !{pick.Name} to version {pick.Picked.Number} ({Date(pick.Picked.Command.CreatedAt)})."
        );

    private static IEnumerable<DiscordSelectComponentOption> Entries(VersionPick pick)
    {
        if (pick.Page.HasNewer)
            yield return new DiscordSelectComponentOption("Newer versions…", EditorIds.Newer);
        foreach (var entry in pick.Page.Entries)
            yield return new DiscordSelectComponentOption(
                Label(entry, pick.Page.Total),
                new CustomCommandVersion(entry.CreatedAt).Value,
                isDefault: entry.CreatedAt == pick.Picked.Command.CreatedAt
            );
        if (pick.Page.HasOlder)
            yield return new DiscordSelectComponentOption("Older versions…", EditorIds.Older);
    }

    private static IEnumerable<DiscordButtonComponent> Buttons(VersionPick pick) =>
        [
            pick.Conflict.IsSome
                ? new DiscordButtonComponent(
                    DiscordButtonStyle.Danger,
                    EditorView.Id(EditorIds.RestoreAnyway, pick.Token),
                    "Restore anyway"
                )
                : new DiscordButtonComponent(
                    DiscordButtonStyle.Success,
                    EditorView.Id(EditorIds.Restore, pick.Token),
                    "↩️ Restore this version",
                    pick.PickedIsCurrent
                ),
            new(
                DiscordButtonStyle.Primary,
                EditorView.Id(EditorIds.EditVersion, pick.Token),
                "✏️ Edit this version"
            ),
            new(
                DiscordButtonStyle.Secondary,
                EditorView.Id(EditorIds.Cancel, pick.Token),
                "Cancel"
            ),
        ];

    private static string Date(DateTimeOffset at) => $"<t:{at.ToUnixTimeSeconds()}:D>";

    /// <summary>"v3 — Jan 4, 2027 by Mara (current)", cut to Discord's limit.</summary>
    [Pure]
    public static string Label(VersionEntry entry, int total) =>
        CommandMessage.Truncate(
            $"v{entry.Number} — {entry.CreatedAt.UtcDateTime.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}"
                + entry.By.Match(name => $" by {name}", () => string.Empty)
                + (entry.Number == total ? " (current)" : string.Empty),
            EditorView.MaxLabelLength
        );
}
