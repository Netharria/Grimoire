// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The User Log part of <c>/UserInfo</c>: the newest usernames and display names.</summary>
public static class NamesInfo<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>How many usernames and display names the part shows.</summary>
    public const int NamesShown = 3;

    public static UserInfoPart<RT> Part { get; } =
        new(Module.UserLog, target =>
            from usernames in Db<RT>.Query<Username>(
                UserLogSql.Usernames(target.User.Id, NamesShown)
            )
            from displayNames in Db<RT>.Query<DisplayName>(
                UserLogSql.DisplayNames(target.Guild, target.User.Id, NamesShown)
            )
            select NamesInfo.Fields(new NameHistory(usernames, displayNames))
        );
}

public static class NamesInfo
{
    /// <summary>"Usernames" and "Display Names", each saying so when none are known.</summary>
    [Pure]
    public static Seq<InfoField> Fields(NameHistory history) =>
        [
            new(
                "Usernames",
                InfoField.List(history.Usernames.Map(name => name.Value), "Unknown Usernames")
            ),
            new(
                "Display Names",
                InfoField.List(
                    history.DisplayNames.Map(name => name.Value),
                    "Unknown Display Names"
                )
            ),
        ];
}

/// <summary>The newest usernames and display names, newest first.</summary>
public sealed record NameHistory(Seq<Username> Usernames, Seq<DisplayName> DisplayNames);
