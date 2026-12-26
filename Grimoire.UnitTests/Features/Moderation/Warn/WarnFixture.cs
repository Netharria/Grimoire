// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Warn;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.UnitTests.Functional.Fakes;

namespace Grimoire.UnitTests.Features.Moderation.Warn;

/// <summary>A guild, a moderator and a target for the /Warn tests.</summary>
internal static class WarnFixture
{
    public const string GuildName = CallFixture.GuildName;
    public static readonly GuildId Guild = CallFixture.Guild;
    public static readonly UserId Moderator = CallFixture.Moderator;
    public static readonly UserId Target = new(40);
    public static readonly SinId SinNumber = new(7);
    public static readonly DateTimeOffset At = CallFixture.At;

    public static Invocation Slash { get; } =
        new(
            "Warn",
            InvocationKind.Slash,
            Guild,
            new ChannelId(20),
            Moderator,
            DiscordPermissions.None,
            At
        );

    public static UserSnapshot User(UserId id, bool bot = false) =>
        new(id, Username.FromDiscord("someone"), None, "https://cdn.test/a.png", bot);

    public static MemberSnapshot MemberOf(UserSnapshot user) =>
        new(
            Guild,
            user,
            None,
            user.AvatarUrl,
            [],
            0,
            DiscordPermissions.None,
            DateTimeOffset.UnixEpoch,
            None
        );

    public static WarnInput Input(UserSnapshot target, string reason = "be nice") =>
        new(CallFixture.Call(), target, reason);

    public static WarnRequest Request(UserSnapshot target, string reason = "be nice") =>
        WarnRequest.Validate(Slash, Input(target, reason)).ShouldSucceed();

    public static string Field(DiscordEmbed embed, string name) =>
        embed.Fields!.Single(field => field.Name == name).Value!;
}
