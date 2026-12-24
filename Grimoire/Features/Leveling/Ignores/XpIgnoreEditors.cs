// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Editors;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary>Answers the XP editors' menus and buttons.</summary>
public sealed class XpIgnoreEditorEvents(InteractionRunner runner)
    : IEventHandler<ComponentInteractionCreatedEventArgs>
{
    public Task HandleEventAsync(
        DiscordClient sender,
        ComponentInteractionCreatedEventArgs eventArgs
    ) => runner.Run(eventArgs, (id, _) => XpIgnoreRoutes<GrimoireRuntime>.Of(id));
}

public static class XpIgnoreRoutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    /// <summary>The channel rules' route, else the members and roles' route, for <paramref name="id" />. Pure.</summary>
    [Pure]
    public static Option<InteractionRoute<RT>> Of(InteractionId id) =>
        ChannelRuleRoutes<RT>.Of(XpIgnoreEditors.Channels, id)
        | ListEditorRoutes<RT>.Of(XpIgnoreEditors.Members, id);
}

/// <summary>
///     XP's two editors, one message with two tabs: the channel rules (Never earn, Always earn) and the ignored members
///     and roles.
/// </summary>
public static class XpIgnoreEditors
{
    /// <summary>The public reply of the text command: its button opens the editors privately.</summary>
    [Pure]
    public static Reply Launcher(ModeratorCall call) =>
        EditorLauncher.Of(
            "XP ignores",
            $"{MentionText.Of(call.Acting.Moderator)} asked to edit them.",
            Channels.Open,
            "✏️ Open the editor"
        );

    public const string ChannelsFeature = "xpch";
    public const string MembersFeature = "xpm";
    private const string Tab = "tab";

    public static ChannelRuleSet<XpExclusions> Channels =>
        new(
            ChannelsFeature,
            "xp_channels",
            "XP · channels",
            "Members earn XP everywhere unless a rule below says otherwise.",
            new RuleWords(
                "XP",
                "✖ Never earn",
                "✔ Always earn",
                "earns XP",
                "no XP",
                "✖ Never earn XP in these channels…",
                "✔ Always earn XP in these channels…"
            ),
            Module.Leveling,
            DiscordPermission.ManageGuild
        )
        {
            Tabs = _ => Tabs(true),
        };

    public static ListEditorSet<XpExclusions> Members =>
        new(
            MembersFeature,
            "xp_members",
            "XP · ignored members and roles",
            "These members, and members with these roles, earn no XP anywhere.",
            "the XP ignore list",
            "*No members or roles are ignored.*",
            "Ignore these members or roles…",
            "Stop ignoring these members or roles…",
            Module.Leveling,
            DiscordPermission.ManageGuild,
            Items,
            (exclusions, picked) => Changed(picked, exclusions.Add(picked.Map(ToXp))),
            (exclusions, picked) => Changed(picked, exclusions.Remove(picked.Map(ToXp)))
        )
        {
            Tabs = _ => Tabs(false),
        };

    /// <summary>The ignored roles, then the ignored members, each by id.</summary>
    [Pure]
    public static Seq<ListTarget> Items(XpExclusions exclusions) =>
        toSeq(
            exclusions
                .Roles.OrderBy(role => role.Value)
                .Select(role => new ListTarget.Role(role).As())
                .ToArray()
        )
        + toSeq(
            exclusions
                .Members.OrderBy(member => member.Value)
                .Select(member => new ListTarget.Member(member).As())
                .ToArray()
        );

    private static XpTarget ToXp(ListTarget target) =>
        target switch
        {
            ListTarget.Member member => new XpTarget.Member(member.Id),
            ListTarget.Role role => new XpTarget.Role(role.Id),
        };

    private static (XpExclusions, Seq<ListTarget>) Changed(
        Seq<ListTarget> picked,
        (XpExclusions Document, IReadOnlySet<XpTarget> Changed) result
    )
    {
        var changed = result.Changed.ToFrozenSet();
        return (result.Document, picked.Filter(target => changed.Contains(ToXp(target))));
    }

    /// <summary>The two tab buttons; the one shown is disabled.</summary>
    private static Seq<DiscordButtonComponent> Tabs(bool onChannels) =>
        [
            new(
                DiscordButtonStyle.Secondary,
                SettingsEditorIds
                    .Of(ChannelsFeature, onChannels ? Tab : SettingsEditorIds.Page, 0)
                    .ToString(),
                "Channels",
                onChannels
            ),
            new(
                DiscordButtonStyle.Secondary,
                SettingsEditorIds
                    .Of(MembersFeature, onChannels ? SettingsEditorIds.Page : Tab, 0)
                    .ToString(),
                "Members & roles",
                !onChannels
            ),
        ];
}
