// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Messages;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.Messages;

/// <summary>Which guild messages are skipped before any work.</summary>
public sealed class MessageSkipTests
{
    [Fact]
    public void ABotMessageOutsideAThread_IsSkipped() =>
        MessageSkip
            .Of(false, DiscordMessageType.Default, false, true)
            .ShouldBe(Some(SkipReason.Bot));

    [Fact]
    public void ASystemMessageOutsideAThread_IsSkipped() =>
        MessageSkip
            .Of(false, DiscordMessageType.GuildMemberJoin, false, false)
            .ShouldBe(Some(SkipReason.System));

    [Fact]
    public void AMessageWithNoType_IsSkippedAsSystem() =>
        MessageSkip.Of(false, null, false, false).ShouldBe(Some(SkipReason.System));

    [Fact]
    public void ABotMessageInAThread_ReachesTheThreadLock() =>
        MessageSkip
            .Of(true, DiscordMessageType.Default, false, true)
            .ShouldBe(Option<SkipReason>.None);

    [Fact]
    public void ASystemMessageInAThread_ReachesTheThreadLock() =>
        MessageSkip
            .Of(true, DiscordMessageType.ChannelPinnedMessage, false, false)
            .ShouldBe(Option<SkipReason>.None);

    [Fact]
    public void AWebhookMessage_IsKept() =>
        MessageSkip
            .Of(false, DiscordMessageType.Default, true, true)
            .ShouldBe(Option<SkipReason>.None);

    [Theory]
    [InlineData(DiscordMessageType.Default)]
    [InlineData(DiscordMessageType.Reply)]
    public void AMemberMessage_IsKept(DiscordMessageType type) =>
        MessageSkip.Of(false, type, false, false).ShouldBe(Option<SkipReason>.None);
}
