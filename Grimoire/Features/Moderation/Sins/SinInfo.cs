// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using System.Globalization;
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>The Moderation part of <c>/UserInfo</c>: the warns, mutes and bans that still count.</summary>
public static class SinInfo<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    public static UserInfoPart<RT> Part { get; } =
        new(Module.Moderation, target =>
            from config in Settings<RT>.Read<ModerationConfig>(target.Guild)
            from rows in Db<RT>.Query<SinSql.SinRow>(
                SinSql.ForUser(target.Guild, target.User.Id, None)
            )
            select SinInfo.Fields(
                SinInfo.ActiveCounts(rows.Map(row => row.ToSin()), config.AutoPardon, target.At)
            )
        );
}

public static class SinInfo
{
    /// <summary>The sins that still count, by type: pardoned and lapsed ones are left out.</summary>
    [Pure]
    public static SinCounts ActiveCounts(
        Seq<Sin> sins,
        AutoPardonWindow window,
        DateTimeOffset now
    ) =>
        SinCounts.Of(
            sins.Filter(sin => SinStanding.Of(sin, window, now).Counts).Map(sin => sin.Type)
        );

    /// <summary>"Warns", "Mutes" and "Bans".</summary>
    [Pure]
    public static Seq<InfoField> Fields(SinCounts counts) =>
        Seq(SinType.Warn, SinType.Mute, SinType.Ban)
            .Map(type => new InfoField(
                SinEmbeds.Plural(type),
                counts[type].ToString(CultureInfo.InvariantCulture)
            ));
}
