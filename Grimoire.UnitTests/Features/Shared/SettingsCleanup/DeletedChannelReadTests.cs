// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

/// <summary>What settings cleanup takes from a channel, thread or role Discord deleted.</summary>
public sealed class DeletedChannelReadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeletedChannel_IsCopied(bool thread) =>
        DeletedChannel
            .Of(10, 500, "old-logs", 2, thread)
            .ShouldBe(
                Some(
                    new DeletedChannel(
                        new GuildId(10),
                        new ChannelId(500),
                        Some("old-logs"),
                        new ModeratorId(2),
                        thread
                    )
                )
            );

    [Fact]
    public void ADeletedDmChannel_IsIgnored() =>
        DeletedChannel.Of(null, 500, "dm", 2, false).IsNone.ShouldBeTrue();

    [Theory]
    [InlineData("old-logs", "old-logs")]
    [InlineData("x", "x")]
    public void AName_IsKept(string name, string kept) =>
        DeletedNames.Of(name).ShouldBe(Some(kept));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingOrEmptyName_IsNone(string? name) =>
        DeletedNames.Of(name).IsNone.ShouldBeTrue();
}
