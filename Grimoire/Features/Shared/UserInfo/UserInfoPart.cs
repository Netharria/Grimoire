// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.UserInfo;

/// <summary>A module's part of <c>/UserInfo</c>: its fields for a user, asked only while the module is on.</summary>
public sealed record UserInfoPart<RT>(
    Module Module,
    Func<UserInfoTarget, Eff<RT, Seq<InfoField>>> Fields
);

/// <summary>Who <c>/UserInfo</c> is about, in which guild and when: the member while they're in the server.</summary>
public sealed record UserInfoTarget(
    GuildId Guild,
    UserSnapshot User,
    Option<MemberSnapshot> Member,
    DateTimeOffset At
);

/// <summary>One of the embed's fields. Every field is inline.</summary>
public sealed record InfoField(string Name, string Value)
{
    /// <summary>The items one per line, or <paramref name="none" /> when there are none.</summary>
    [Pure]
    public static string List(Seq<string> items, string none) =>
        items.IsEmpty ? none : string.Join('\n', items);
}
