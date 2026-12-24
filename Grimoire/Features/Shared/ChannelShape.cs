// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>
///     The text shapes of a channel: a mention, a link or a bare id. Pure. A channel name is never matched.
/// </summary>
public static partial class ChannelShape
{
    /// <summary>
    ///     The channel's id when <paramref name="word" /> is a mention, a link to this server, or a bare id.
    /// </summary>
    [Pure]
    public static Option<ChannelId> Parse(string word, GuildId guild)
    {
        if (MentionPattern().Match(word) is { Success: true } mention)
            return Id(mention.Groups[1].Value);
        if (LinkPattern().Match(word) is { Success: true } link)
            return link.Groups[1].Value == guild.Value.ToString(CultureInfo.InvariantCulture)
                ? Id(link.Groups[2].Value)
                : None;
        return BarePattern().IsMatch(word) ? Id(word) : None;
    }

    private static Option<ChannelId> Id(string digits) =>
        ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? new ChannelId(id)
            : None;

    [GeneratedRegex(@"^<#(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(
        @"^https?://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(\d+)/(\d{17,20})/?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    )]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^\d{17,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex BarePattern();
}
