// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Moderation.ModSettings;

public static class ModerationLogs
{
    public static LogChannelKind PublicBan { get; } =
        LogChannelKind.For(GuildLogType.PublicModeration, "the public ban log", GrimoireColor.Purple);
}
