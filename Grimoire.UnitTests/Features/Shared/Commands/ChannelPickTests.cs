// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Commands;

/// <summary>A text command's channel word: off, here, an option's name, or a channel.</summary>
public sealed class ChannelPickTests
{
    private const ulong Channel = 123456789012345678;

    [Theory]
    [InlineData("off", ChannelOption.Off)]
    [InlineData("OFF", ChannelOption.Off)]
    [InlineData("here", ChannelOption.CurrentChannel)]
    [InlineData("currentchannel", ChannelOption.CurrentChannel)]
    [InlineData("SelectChannel", ChannelOption.SelectChannel)]
    public void AWord_IsItsOption(string word, ChannelOption option) =>
        ChannelPick.Read(word, Guild).ShouldBe(Some(new ChannelPick(option, None)));

    [Theory]
    [InlineData("<#123456789012345678>")]
    [InlineData("123456789012345678")]
    [InlineData("https://discord.com/channels/10/123456789012345678")]
    public void AChannel_IsSelected_ByItsId(string word) =>
        ChannelPick
            .Read(word, Guild)
            .ShouldBe(
                Some(new ChannelPick(ChannelOption.SelectChannel, Some(new ChannelId(Channel))))
            );

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("general")]
    [InlineData("https://discord.com/channels/11/123456789012345678")]
    public void AnythingElse_IsNone(string word) =>
        ChannelPick.Read(word, Guild).IsNone.ShouldBeTrue();

    [Fact]
    public void TheChoices_AreTheOptions_InOrder() =>
        Enum.GetValues<ChannelOption>().Select(option => (int)option).ShouldBe([0, 1, 2]);
}
