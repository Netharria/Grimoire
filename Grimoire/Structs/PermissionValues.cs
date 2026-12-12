// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Structs;

public struct PermissionValues
{
    public static DiscordPermissions LockPermissions
        => new(DiscordPermission.SendMessages, DiscordPermission.SendThreadMessages, DiscordPermission.SendTtsMessages,
            DiscordPermission.AddReactions);

    /// <summary>
    ///     What a lock or a mute denies on voice and stage channels: Connect and Speak, and what the text set denies,
    ///     apart from Send Thread Messages.
    /// </summary>
    public static DiscordPermissions VoiceLockPermissions
        => new(DiscordPermission.Connect, DiscordPermission.Speak, DiscordPermission.SendMessages,
            DiscordPermission.SendTtsMessages, DiscordPermission.AddReactions);
}
