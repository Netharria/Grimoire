// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.Shared.Editors;

/// <summary>The settings editors' custom ids: "feature:action:page", and a menu's with a redraw stamp.</summary>
public static class SettingsEditorIds
{
    public const string Open = "open";
    public const string Page = "page";

    /// <summary>"<paramref name="feature" />:<paramref name="action" />:<paramref name="page" />".</summary>
    [Pure]
    public static InteractionId Of(string feature, string action, int page) =>
        new(feature, action, page.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    ///     A select menu's id: "<paramref name="feature" />:<paramref name="action" />:page.stamp", with a stamp from
    ///     <paramref name="drawn" /> that differs on each redraw.
    /// </summary>
    [Pure]
    public static InteractionId Menu(
        string feature,
        string action,
        int page,
        DateTimeOffset drawn
    ) =>
        new(
            feature,
            action,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{page}.{drawn.ToUnixTimeMilliseconds() % StampModulus}"
            )
        );

    private const long StampModulus = 1_000_000;

    /// <summary>
    ///     The page in an id's last part ("3", or a menu's "3.123456"), or None when it isn't a page number.
    /// </summary>
    [Pure]
    public static Option<int> PageOf(InteractionId id) =>
        id.Token.Split('.') switch
        {
            [var page] => Number(page),
            [var page, var stamp] when Number(stamp).IsSome => Number(page),
            _ => None,
        };

    private static Option<int> Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? Some(number)
            : None;
}
