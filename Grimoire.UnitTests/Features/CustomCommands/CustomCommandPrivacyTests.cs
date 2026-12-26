// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Boundary;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class CustomCommandPrivacyTests
{
    public static TheoryData<ChannelLockKind, DiscordPermission?, bool> Rows =>
        new()
        {
            { ChannelLockKind.None, null, false },
            { ChannelLockKind.Thread, null, true },
            { ChannelLockKind.Thread, DiscordPermission.SendMessages, true },
            { ChannelLockKind.Thread, DiscordPermission.ManageMessages, false },
            { ChannelLockKind.Thread, DiscordPermission.Administrator, false },
            { ChannelLockKind.Channel, null, true },
            { ChannelLockKind.Channel, DiscordPermission.ManageMessages, true },
            { ChannelLockKind.Channel, DiscordPermission.SendMessages, false },
            { ChannelLockKind.Channel, DiscordPermission.Administrator, false },
        };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Decide_FollowsEachLocksOwnRule(
        ChannelLockKind lockOn,
        DiscordPermission? permission,
        bool isPrivate
    )
    {
        var permissions = permission is { } held
            ? new DiscordPermissions(held)
            : DiscordPermissions.None;

        CustomCommandPrivacy
            .Decide(lockOn, permissions)
            .ShouldBe(isPrivate ? Privacy.Private : Privacy.Public);
    }
}
