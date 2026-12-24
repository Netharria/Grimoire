// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Awards;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Awards;

/// <summary><c>/Reclaim</c>: reading text's word, checking the request, and the action against the fake runtime.</summary>
public sealed class ReclaimXpTests
{
    private readonly TestEnv _env = new();

    private static Validation<Error, ReclaimRequest> Request(ReclaimLead lead, long amount = 0) =>
        ReclaimRequest.Validate(
            Slash("Reclaim"),
            new ReclaimInput(Call(), User(Earner), lead, amount)
        );

    private static ReclaimLead Choice(XpOption option) => new(option, None, false);

    private void Takes(long taken)
    {
        this._env.Database.Affects(XpSql.ReclaimLockName, 1);
        this._env.Database.Returns(XpSql.ReclaimName, taken);
    }

    [Theory]
    [InlineData("all", XpOption.All, null)]
    [InlineData("ALL", XpOption.All, null)]
    [InlineData(" all ", XpOption.All, null)]
    [InlineData("100", XpOption.Amount, 100L)]
    [InlineData("0", XpOption.Amount, 0L)]
    public void ReadsAWord(string word, XpOption option, long? amount) =>
        ReclaimLead.Read(word).ShouldBe(new ReclaimLead(option, Optional(amount), false));

    [Theory]
    [InlineData("some")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData("99999999999999999999")]
    [InlineData("")]
    public void AnythingElse_IsUnreadable(string word) =>
        ReclaimLead.Read(word).Unreadable.ShouldBeTrue();

    [Fact]
    public void All_IgnoresTheAmount() =>
        Request(Choice(XpOption.All), 50).ShouldSucceed().Amount.ShouldBe(new ReclaimAmount.All());

    [Fact]
    public void AnAmount_FromSlash() =>
        Request(Choice(XpOption.Amount), 50)
            .ShouldSucceed()
            .Amount.Limit.Map(xp => xp.Value)
            .ShouldBe(Some(50L));

    [Fact]
    public void AnAmount_FromText_WinsOverTheSlashOption() =>
        Request(ReclaimLead.Read("30"), 50)
            .ShouldSucceed()
            .Amount.Limit.Map(xp => xp.Value)
            .ShouldBe(Some(30L));

    [Theory]
    [InlineData("0")]
    [InlineData(null)]
    public void NoAmount_IsRefused(string? word) =>
        Request(word is null ? Choice(XpOption.Amount) : ReclaimLead.Read(word))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(ReclaimRequest.AmountMissing);

    [Fact]
    public void UnreadableText_IsRefused_WithTheForms() =>
        Request(ReclaimLead.Read("some"), 50)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(ReclaimRequest.Unreadable);

    [Fact]
    public void TheSpan_NamesTheChoice_NeverTheAmount()
    {
        ReclaimLead
            .Read("123")
            .SpanTags.Map(tag => tag.ToString())
            .ShouldNotContain(tag => tag.Contains("123", StringComparison.Ordinal));
        ReclaimLead.Read("some").SpanTags.Count.ShouldBe(1);
    }

    [Fact]
    public async Task TakesUnderTheLock_InOneTransaction_AndLogsTheModerator()
    {
        this.Takes(30);

        var reply = await this
            ._env.Run(
                ReclaimXp<GrimoireRuntime>.Run(Request(Choice(XpOption.Amount), 50).ShouldSucceed())
            )
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe($"30 xp has been taken from <@{Earner}>.");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"30 xp has been taken from <@{Earner}> by <@{Moderator}>."));
        this._env.Database.Calls.Map(call => call.Name)
            .ShouldBe([XpSql.ReclaimLockName, XpSql.ReclaimName]);
        this._env.Journal.Entries.ShouldContain("commit");
        this._env.Telemetry.Counts.Single(count => count.Counter == Counter.XpAdjusted)
            .Tags.Find(LevelingTelemetry.XpAdjustment)
            .ShouldBe(Some<object>("reclaim"));
    }

    [Fact]
    public async Task NothingToTake_IsNotFound_AndCountsNothing()
    {
        this.Takes(0);

        (
            await this._env.Run(
                ReclaimXp<GrimoireRuntime>.Run(Request(Choice(XpOption.All)).ShouldSucceed())
            )
        )
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe($"<@{Earner}> has no xp to take.");
        this._env.Telemetry.Counts.ShouldNotContain(count => count.Counter == Counter.XpAdjusted);
    }

    [Fact]
    public async Task AReclaim_IsCountedWithoutALevelUp()
    {
        this.Takes(10);

        await this
            ._env.Run(ReclaimXp<GrimoireRuntime>.Run(Request(Choice(XpOption.All)).ShouldSucceed()))
            .ShouldSucceed();

        this._env.Telemetry.Counts.Single(count => count.Counter == Counter.XpAdjusted)
            .Tags.Find(LevelingTelemetry.XpLevelUp)
            .ShouldBe(Some<object>(false));
    }
}
