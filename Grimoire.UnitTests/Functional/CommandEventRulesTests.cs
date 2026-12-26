// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;

namespace Grimoire.UnitTests.Functional;

/// <summary>What the DSharpPlus command events decide and write.</summary>
public sealed class CommandEventRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(2000, false)]
    [InlineData(2001, true)]
    [InlineData(-1, false)]
    public void ACommand_IsSlow_PastItsLimit(long durationMs, bool slow) =>
        CommandEventRules.IsSlow(durationMs, CommandBoundary.SlowCommandMs).ShouldBe(slow);

    [Fact]
    public void ACommandWithALongerLimit_IsSlowOnlyPastIt()
    {
        CommandEventRules.IsSlow(60_000, 120_000).ShouldBeFalse();
        CommandEventRules.IsSlow(120_001, 120_000).ShouldBeTrue();
    }

    [Fact]
    public void ASlowCommand_RaisesAWarning_NamingItAndItsTime()
    {
        var alert = CommandEventRules.SlowAlert("mute", 2500, Some(new GuildId(7)));

        alert.Severity.ShouldBe(AlertSeverity.Warning);
        alert.Type.ShouldBe(AlertType.SlowCommand);
        alert.Discriminator.ShouldBe(Some("mute"));
        alert.Message.ShouldBe("mute took 2500ms");
        alert.Guild.ShouldBe(Some(new GuildId(7)));
    }

    [Fact]
    public void TheElapsedTime_IsFromDiscordsCreationTime() =>
        CommandEventRules.ElapsedMs(_now.AddMilliseconds(-1500), _now).ShouldBe(1500);

    [Fact]
    public void TheElapsedTime_IsMinusOne_WhenUnknown() =>
        CommandEventRules.ElapsedMs(null, _now).ShouldBe(-1);

    [Theory]
    [InlineData(0)]
    [InlineData(250)]
    public void AKnownElapsedTime_IsRecorded(long elapsedMs) =>
        CommandEventRules.Duration(elapsedMs).ShouldBe(Some(TimeSpan.FromMilliseconds(elapsedMs)));

    [Fact]
    public void AnUnknownElapsedTime_IsNotRecorded() =>
        CommandEventRules.Duration(-1).IsNone.ShouldBeTrue();

    [Theory]
    [InlineData(true, "slash")]
    [InlineData(false, "text")]
    public void TheKindTag_IsSlashOrText(bool slash, string kind) =>
        CommandEventRules.Kind(slash).ShouldBe(kind);

    [Fact]
    public void TheArgumentLine_QuotesEachValue() =>
        CommandEventRules
            .ArgumentLine([("user", (object?)42), ("reason", "spam"), ("silent", null)])
            .ShouldBe(" user '42' reason 'spam' silent ''");

    [Fact]
    public void TheArgumentLine_IsEmpty_WithoutArguments() =>
        CommandEventRules.ArgumentLine([]).ShouldBeEmpty();

    [Fact]
    public void TheMissingPermissionReply_GivesTheSummaryAndFix() =>
        CommandEventRules
            .MissingPermissionText("I can't do that.", "Give me Manage Roles.")
            .ShouldBe("I can't do that.\n**Suggested fix:** Give me Manage Roles.");

    [Fact]
    public void TheChecksFailedReply_ListsEachReasonOnce() =>
        CommandEventRules
            .ChecksFailedText(["Needs a server.", "Needs Ban Members.", "Needs a server."])
            .ShouldBe("Needs a server.\nNeeds Ban Members.");

    [Fact]
    public void TheErrorReply_QuotesTheErrorId() =>
        CommandEventRules
            .ErrorText("mute", "abc123")
            .ShouldBe("Encountered exception while executing mute [ID abc123]");
}
