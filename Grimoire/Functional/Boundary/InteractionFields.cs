// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>What <see cref="InteractionRunner" /> reads from an interaction, over plain values. Pure.</summary>
public static class InteractionFields
{
    /// <summary>A menu's chosen values; none for a button, which sends no values.</summary>
    [Pure]
    public static Seq<string> Selected(IEnumerable<string>? values) => toSeq(values ?? []);

    /// <summary>A modal's text inputs by custom id; an input sent without a value is empty.</summary>
    [Pure]
    public static HashMap<string, string> Fields(
        IEnumerable<(string CustomId, string? Value)> inputs
    ) => toHashMap(inputs.Select(input => (input.CustomId, input.Value ?? string.Empty)));

    /// <summary>
    ///     The interaction as an invocation of <paramref name="route" />: slash-like, with no permissions outside a
    ///     guild.
    /// </summary>
    [Pure]
    public static Invocation Invocation(
        string route,
        ulong? guild,
        ulong channel,
        ulong user,
        DiscordPermissions? permissions,
        DateTimeOffset at
    ) =>
        new(
            $"interaction {route}",
            InvocationKind.Slash,
            Optional(guild).Map(id => new GuildId(id)),
            new ChannelId(channel),
            new UserId(user),
            permissions ?? DiscordPermissions.None,
            at
        );
}
