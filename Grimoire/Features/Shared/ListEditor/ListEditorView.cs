// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Editors;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>
///     The list editor: the list's heading, a page of its members and roles as mentions, an add and a remove menu,
///     and a pager. The menus never hold the list, so it has no size limit.
/// </summary>
public static class ListEditorView
{
    [Pure]
    public static int Pages(int count) => Math.Max(1, (count + PageSize - 1) / PageSize);

    public const int PageSize = 20;

    /// <summary>
    ///     Top to bottom: the title and what the list is; the page's entries; <paramref name="status" /> and the page
    ///     number; the add and remove menus; then the pager and the set's tabs. Never pings.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Of<TDoc>(
        ListEditorSet<TDoc> set,
        Seq<ListTarget> items,
        int page,
        string status,
        DateTimeOffset drawn
    )
        where TDoc : class, ISettingsDocument<TDoc>
    {
        var pages = Pages(items.Count);
        var shown = Math.Clamp(page, 0, pages - 1);
        var builder = new DiscordInteractionResponseBuilder()
            .EnableV2Components()
            .AddMentions([])
            .AddTextDisplayComponent($"## {set.Title}\n{set.About}")
            .AddSeparatorComponent(new DiscordSeparatorComponent(true))
            .AddTextDisplayComponent(
                items.IsEmpty
                    ? set.Empty
                    : string.Join(
                        '\n',
                        items.Skip(shown * PageSize).Take(PageSize).Map(item => item.Mention)
                    )
            )
            .AddSeparatorComponent(new DiscordSeparatorComponent(true));
        var footer = string.Join(
            '\n',
            new[] { status, pages > 1 ? $"-# Page {shown + 1} of {pages}" : string.Empty }.Where(
                text => text.Length > 0
            )
        );
        if (footer.Length > 0)
            builder.AddTextDisplayComponent(footer);
        builder
            .AddActionRowComponent(Menu(set.Feature, ListEditorIds.Add, shown, drawn, set.AddMenu))
            .AddActionRowComponent(
                Menu(set.Feature, ListEditorIds.Remove, shown, drawn, set.RemoveMenu)
            );
        var buttons = Pager(set.Feature, shown, pages) + set.Tabs(shown);
        return buttons.IsEmpty
            ? builder
            : builder.AddActionRowComponent(new DiscordActionRowComponent(buttons));
    }

    private static DiscordActionRowComponent Menu(
        string feature,
        string action,
        int page,
        DateTimeOffset drawn,
        string placeholder
    ) =>
        new([
            new DiscordMentionableSelectComponent(
                SettingsEditorIds.Menu(feature, action, page, drawn).ToString(),
                placeholder,
                minOptions: 1,
                maxOptions: 25
            ),
        ]);

    private static Seq<DiscordButtonComponent> Pager(string feature, int page, int pages) =>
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
