// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>Plain lines in the moderation log.</summary>
public static class ModerationLog<RT>
    where RT : Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>A line in the moderation log, stamped <paramref name="now" />.</summary>
    public static Eff<RT, Unit> Line(GuildId guild, DateTimeOffset now, string text) =>
        GuildLogs<RT>.Post(GuildLogMessage.Text(guild, GuildLogType.Moderation, now, text));
}
