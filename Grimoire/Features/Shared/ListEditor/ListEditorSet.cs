// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>A member or a role on a list.</summary>
public abstract record ListTarget
{
    private ListTarget()
    {
    }

    public sealed record Member(UserId Id) : ListTarget;

    public sealed record Role(RoleId Id) : ListTarget;

    /// <summary>The target as a mention: "&lt;@1&gt;" or "&lt;@&amp;2&gt;".</summary>
    public string Mention => this switch
    {
        Member member => MentionText.Of(member.Id),
        Role role => RoleExtensions.Mention(role.Id),
        _ => throw new InvariantViolationException($"Unknown list target {this.GetType().Name}.")
    };
}

/// <summary>
///     One list shown by the list editor: its custom id prefix, telemetry name, wording, module and permission, and
///     how to read and change it in its document.
/// </summary>
/// <param name="Feature">The custom ids' prefix, at most five characters.</param>
/// <param name="Editor">The bounded telemetry name: <c>xp_members</c>.</param>
/// <param name="Noun">The list, mid-sentence: "the XP ignore list".</param>
/// <param name="Empty">What the editor shows for an empty list.</param>
/// <param name="Items">The list's members and roles: roles first, each kind by id.</param>
/// <param name="Add">The document with the targets added, and those that weren't on it already.</param>
/// <param name="Remove">The document without the targets, and those that were on it.</param>
public sealed record ListEditorSet<TDoc>(
    string Feature,
    string Editor,
    string Title,
    string About,
    string Noun,
    string Empty,
    string AddMenu,
    string RemoveMenu,
    Module Module,
    DiscordPermission Permission,
    Func<TDoc, Seq<ListTarget>> Items,
    Func<TDoc, Seq<ListTarget>, (TDoc Document, Seq<ListTarget> Added)> Add,
    Func<TDoc, Seq<ListTarget>, (TDoc Document, Seq<ListTarget> Removed)> Remove)
    where TDoc : class, ISettingsDocument<TDoc>
{
    /// <summary>Buttons beside the pager: another view of the same editor.</summary>
    public Func<int, Seq<DiscordButtonComponent>> Tabs { get; init; } = _ => [];

    /// <summary>The launcher's button: opens the editor on its first page.</summary>
    [Pure]
    public InteractionId Open => ChannelRuleIds.Of(this.Feature, ChannelRuleIds.Open, 0);
}

public static class ListEditorIds
{
    public const string Add = "add";
    public const string Remove = "remove";
}

/// <summary>What one menu choice does with the picked members and roles.</summary>
public enum ListChange
{
    Add,
    Remove
}
