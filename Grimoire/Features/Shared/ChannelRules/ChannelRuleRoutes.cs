// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>
///     The channel rules editor's routes for one setting: <c>open</c> (the launcher's button, a new private editor),
///     <c>page</c>, and the three menus. Each carries the setting's module and permission.
/// </summary>
public static class ChannelRuleRoutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    /// <summary>The route for <paramref name="id" /> when it's one of <paramref name="set" />'s. Pure.</summary>
    [Pure]
    public static Option<InteractionRoute<RT>> Of<TDoc>(ChannelRuleSet<TDoc> set, InteractionId id)
        where TDoc : class, ISettingsDocument<TDoc> =>
        id.Feature != set.Feature
            ? None
            : from page in SettingsEditorIds.PageOf(id)
            from act in Act(set, id.Action, page)
            select new InteractionRoute<RT>(
                $"{set.Editor}.{id.Action}",
                set.Module,
                set.Permission,
                act
            );

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Act<TDoc>(
        ChannelRuleSet<TDoc> set,
        string action,
        int page
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        action switch
        {
            SettingsEditorIds.Open => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
                (_, call) =>
                    OpenChannelRules<RT>
                        .View(set, call, 0, string.Empty)
                        .Map(Answer (view) => new Answer.Private(view))
            ),
            SettingsEditorIds.Page => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
                (_, call) =>
                    OpenChannelRules<RT>
                        .View(set, call, page, string.Empty)
                        .Map(Answer (view) => new Answer.Update(view))
            ),
            ChannelRuleIds.Never => Change(set, page, picked => new ChannelRuleChange.Set(
                picked,
                ChannelRule.Never
            )),
            ChannelRuleIds.Always => Change(set, page, picked => new ChannelRuleChange.Set(
                picked,
                ChannelRule.Always
            )),
            ChannelRuleIds.Clear => Change(set, page, picked => new ChannelRuleChange.Clear(
                picked
            )),
            _ => None,
        };

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Change<TDoc>(
        ChannelRuleSet<TDoc> set,
        int page,
        Func<Seq<ChannelId>, ChannelRuleChange> change
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
            (interaction, call) =>
                ApplyChannelRule<RT>.Run(set, change(Picked(interaction)), page, call)
        );

    /// <summary>A channel menu's picks as channel ids; anything that isn't an id is left out.</summary>
    [Pure]
    public static Seq<ChannelId> Picked(Interaction interaction) =>
        interaction.Values.Choose(value =>
            ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? Some(new ChannelId(id))
                : None
        );
}
