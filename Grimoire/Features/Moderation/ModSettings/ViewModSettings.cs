// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using System.Globalization;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.ModSettings;

/// <summary><c>/ModSettings View</c>: whether the module is on, the auto pardon window, the public ban log and the mute role.</summary>
public static class ViewModSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, Module.Moderation)
        from moderation in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from banLog in ChannelLine<RT>.Of(moderation.PublicModerationLogChannel)
        from muteRole in MuteRoleLookup<RT>.Of(call.Guild, moderation.MuteRole)
        select ViewModSettings.Render(enabled, moderation.AutoPardon, banLog, muteRole);
}

public static class ViewModSettings
{
    public const string Title = "Moderation settings";

    [Pure]
    public static Reply Render(bool enabled, AutoPardonWindow window, ChannelLine banLog, MuteRoleState muteRole) =>
        Reply.Of(GrimoireColor.Purple,
            $"**Module Enabled:** {enabled}\n"
            + $"**Auto pardon after:** {AutoPardonText.Of(window.Length)}\n"
            + $"**Public ban log:** {ChannelLine.Text(banLog)}\n"
            + $"**Mute role:** {MuteRoleLookup.Text(muteRole)}",
            Title);
}

/// <summary>An auto pardon window as the replies and the View say it: in years, months (30 days) or days.</summary>
public static class AutoPardonText
{
    [Pure]
    public static string Of(TimeSpan length)
    {
        var days = (long)length.TotalDays;
        return days % 365 == 0 ? Count(days / 365, "year")
            : days % 30 == 0 ? Count(days / 30, "month")
            : Count(days, "day");
    }

    [Pure]
    private static string Count(long amount, string unit) =>
        $"{amount.ToString(CultureInfo.InvariantCulture)} {unit}{(amount == 1 ? "" : "s")}";
}
