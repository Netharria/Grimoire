// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;

namespace Grimoire.Features.Shared.Editors;

/// <summary>
///     The public reply a text command posts in place of an editor: what it edits, who asked, and one button that opens
///     the editor privately for whoever presses it.
/// </summary>
public static class EditorLauncher
{
    /// <summary>
    ///     "<paramref name="title" />", "<paramref name="asked" />" and the note, with the button
    ///     <paramref name="label" /> sending <paramref name="button" />.
    /// </summary>
    [Pure]
    public static Reply Of(string title, string asked, InteractionId button, string label) =>
        Reply.Message(
            new ReplyMessage(
                string.Empty,
                Some(Replies.Embed(GrimoireColor.Purple, $"{asked}\n{Note}", title)),
                []
            )
            {
                Buttons =
                [
                    new DiscordButtonComponent(
                        DiscordButtonStyle.Primary,
                        button.ToString(),
                        label
                    ),
                ],
            }
        );

    public const string Note = "-# The editor opens privately for whoever presses the button.";
}
