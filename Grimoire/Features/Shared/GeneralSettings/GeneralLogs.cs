// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Shared.GeneralSettings;

public static class GeneralLogs
{
    public static LogChannelKind Moderation { get; } =
        LogChannelKind.For(GuildLogType.Moderation, "the moderation log", GrimoireColor.Purple);
}
