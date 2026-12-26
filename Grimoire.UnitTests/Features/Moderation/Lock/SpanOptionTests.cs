// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Telemetry;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>The span tags of the moderation commands' own argument types: lengths and channels, never text.</summary>
public sealed class SpanOptionTests
{
    [Fact]
    public void AValidLength_IsItsSeconds() =>
        new DurationText("2h").SpanTags.ShouldBe([new OptionTag("seconds", 7200.0)]);

    [Fact]
    public void AnInvalidLength_IsInvalid_NeverItsText() =>
        new DurationText("spamming").SpanTags.ShouldBe([OptionTag.Of("invalid")]);

    [Fact]
    public void ALockLead_IsItsLength_AndItsTextChannel() =>
        new LockLead(Some(TextId), new DurationText("10m")).SpanTags.ShouldBe([
            new OptionTag("seconds", 600.0),
            new OptionTag("channel", CommandOptions.Id(TextId.Value)),
        ]);

    [Fact]
    public void ALockLeadWithoutAChannel_IsOnlyItsLength() =>
        new LockLead(None, new DurationText("10m")).SpanTags.ShouldBe([
            new OptionTag("seconds", 600.0),
        ]);

    [Fact]
    public void APickedChannel_IsItsId() =>
        new ChannelArgument(Some(Text), None, None).SpanTags.ShouldBe([
            OptionTag.Of(CommandOptions.Id(TextId.Value)),
        ]);

    [Fact]
    public void ANamedChannel_IsItsId() =>
        new LeadingChannel(new ChannelArgument(None, Some(VoiceId), None)).SpanTags.ShouldBe([
            OptionTag.Of(CommandOptions.Id(VoiceId.Value)),
        ]);

    [Fact]
    public void TheRestOfATextCommand_IsText_NeverTheReason() =>
        new TrailingChannel(
            new ChannelArgument(None, None, Some("raid in progress"))
        ).SpanTags.ShouldBe([OptionTag.Of("text")]);

    [Fact]
    public void NothingGiven_IsNoTag() => default(ChannelArgument).SpanTags.ShouldBeEmpty();
}
