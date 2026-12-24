// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.MemberNames;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>The custom commands' wording: replies and mod-log lines. Pure.</summary>
public static class CustomCommandEmbeds
{
    /// <summary>A command's stored embed colour as Discord's.</summary>
    [Pure]
    public static DiscordColor Colour(CustomCommandEmbedColor color) => new(color.Value);

    [Pure]
    public static string NotFound(CustomCommandName name) => $"No command named `{name}` exists.";

    public static string Lines(Seq<CustomCommandSql.RankingRow> rows) =>
        string.Join(
            "\n",
            rows.Select(
                (row, index) =>
                    $"**{index + 1}.** {MemberName.Of(Optional(row.DisplayName), Optional(row.Username), row.User).Text} "
                    + $"— {row.Uses} uses"
            )
        );
}
