// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Leveling.MemberLevel;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.UserInfo;

/// <summary>Every module's part of <c>/UserInfo</c>, in the embed's order.</summary>
public static class UserInfoParts<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Seq<UserInfoPart<RT>> All { get; } =
    [NamesInfo<RT>.Part, LevelInfo<RT>.Part, SinInfo<RT>.Part];
}
