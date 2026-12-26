// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Shared.Editors;

/// <summary>What the settings editors' views share: the footer and the pager.</summary>
public static class SettingsEditorView
{
    /// <summary><paramref name="status" />, then "Page n of m" when there's more than one page; empty when neither shows.</summary>
    [Pure]
    public static string Footer(string status, int page, int pages)
    {
        var pageLine = pages > 1 ? $"-# Page {page + 1} of {pages}" : string.Empty;
        return string.Join('\n', new[] { status, pageLine }.Where(text => text.Length > 0));
    }

    /// <summary>The ◀ and ▶ buttons, each disabled at its end; none for a single page.</summary>
    [Pure]
    public static Seq<DiscordButtonComponent> Pager(string feature, int page, int pages) =>
        pages <= 1
            ? []
            :
            [
                new DiscordButtonComponent(
                    DiscordButtonStyle.Secondary,
                    SettingsEditorIds.Of(feature, SettingsEditorIds.Page, page - 1).ToString(),
                    "◀",
                    page == 0
                ),
                new DiscordButtonComponent(
                    DiscordButtonStyle.Secondary,
                    SettingsEditorIds.Of(feature, SettingsEditorIds.Page, page + 1).ToString(),
                    "▶",
                    page >= pages - 1
                ),
            ];
}
