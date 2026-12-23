// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>The list editor drawn from the document (a cache read): a slash command's opening, or a page.</summary>
public static class OpenListEditor<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>A slash command's opening: the editor on its first page.</summary>
    public static Eff<RT, Opening> Run<TDoc>(ListEditorSet<TDoc> set, ModeratorCall call)
        where TDoc : class, ISettingsDocument<TDoc> =>
        View(set, call, 0, string.Empty).Map(Opening (view) => new Opening.Message(view));

    /// <summary>The editor on <paramref name="page" />, with <paramref name="status" /> under the list.</summary>
    public static Eff<RT, DiscordInteractionResponseBuilder> View<TDoc>(
        ListEditorSet<TDoc> set,
        ModeratorCall call,
        int page,
        string status
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        Settings<RT>
            .Read<TDoc>(call.Guild)
            .Map(document => ListEditorView.Of(set, set.Items(document), page, status, call.At));
}
