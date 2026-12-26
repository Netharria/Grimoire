// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Shared.GuildStatus;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

internal static class InviteFixture
{
    public static InviteSnapshot Invite(
        string code,
        int uses = 0,
        int maxUses = 0,
        string? inviter = "mod",
        InviteExpiry? expiry = null
    ) =>
        new(
            InviteCode.FromDiscord(code),
            InviteUrl.FromDiscord($"https://discord.gg/{code}"),
            Optional(inviter).Map(Username.FromDiscord),
            uses,
            InviteLimit.Of(maxUses),
            expiry ?? new InviteExpiry.Never()
        );

    public static InviteListing Listing(params InviteSnapshot[] invites) =>
        new(toSeq(invites), false);

    public static Option<GuildInvites> Tracked(params InviteSnapshot[] invites) =>
        Some(InviteTracking.Track(None, Listing(invites), At));

    public static Option<GuildInvites> WithGone(
        Option<GuildInvites> state,
        string code,
        DateTimeOffset at
    ) => InviteTracking.Deleted(state, InviteCode.FromDiscord(code), at).After;

    public static InviteMatch Match(
        Option<GuildInvites> before,
        InviteListing listing,
        DateTimeOffset? at = null
    ) => InviteTracking.Listed(before, listing, at ?? At).Match;
}

public sealed class InviteLimitAndExpiryTests
{
    [Fact]
    public void ALimitOfZero_IsUnlimited_AndNeverHasOneLeft()
    {
        InviteLimit.Of(0).ShouldBe(new InviteLimit.Unlimited());
        InviteLimit.Of(0).HasOneLeft(0).ShouldBeFalse();
    }

    [Fact]
    public void ALimit_HasOneLeft_OnlyOneShortOfIt()
    {
        InviteLimit.Of(5).ShouldBe(new InviteLimit.UpTo(5));
        InviteLimit.Of(5).HasOneLeft(4).ShouldBeTrue();
        InviteLimit.Of(5).HasOneLeft(3).ShouldBeFalse();
        InviteLimit.Of(5).HasOneLeft(5).ShouldBeFalse();
        InviteLimit.Of(1).HasOneLeft(0).ShouldBeTrue();
    }

    [Fact]
    public void AMaxAgeOfZero_NeverExpires()
    {
        InviteExpiry.Of(At, 0).ShouldBe(new InviteExpiry.Never());
        InviteExpiry.Of(At, 0).HasPassed(At.AddYears(10)).ShouldBeFalse();
    }

    [Fact]
    public void AMaxAge_ExpiresThatManySecondsAfterCreation()
    {
        var expiry = InviteExpiry.Of(At, 1800);

        expiry.ShouldBe(new InviteExpiry.At(At.AddMinutes(30)));
        expiry.HasPassed(At.AddMinutes(30).AddTicks(-1)).ShouldBeFalse();
        expiry.HasPassed(At.AddMinutes(30)).ShouldBeTrue();
    }
}

public sealed class InviteTrackingTests
{
    [Fact]
    public void AnUntrackedGuild_IsUntracked_AndTheListingStartsIt()
    {
        var (match, after) = InviteTracking.Listed(
            None,
            InviteFixture.Listing(InviteFixture.Invite("a", 3)),
            At
        );

        match.ShouldBe(new InviteMatch.Untracked());
        after
            .Invites.Find(InviteCode.FromDiscord("a"))
            .ShouldBe(Some<TrackedInvite>(new TrackedInvite.Live(InviteFixture.Invite("a", 3))));
    }

    [Fact]
    public void AnInviteWhoseUsesWentUp_IsFound_WithItsListedUses()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("a", 4),
            InviteFixture.Invite("b", 9)
        );

        InviteFixture
            .Match(
                before,
                InviteFixture.Listing(InviteFixture.Invite("a", 5), InviteFixture.Invite("b", 9))
            )
            .ShouldBe(new InviteMatch.Found(InviteFixture.Invite("a", 5), 5));
    }

    [Fact]
    public void ANewInviteWithAUse_IsFound()
    {
        var before = InviteFixture.Tracked(InviteFixture.Invite("a", 4));

        InviteFixture
            .Match(
                before,
                InviteFixture.Listing(InviteFixture.Invite("a", 4), InviteFixture.Invite("b", 1))
            )
            .ShouldBe(new InviteMatch.Found(InviteFixture.Invite("b", 1), 1));
    }

    [Fact]
    public void ANewInviteWithNoUse_IsNotACandidate()
    {
        var before = InviteFixture.Tracked();

        InviteFixture
            .Match(
                before,
                InviteFixture.Listing(InviteFixture.Invite("a"), InviteFixture.Invite("b"))
            )
            .ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void AVanishedInviteWithOneUseLeft_IsFound_CountingThisJoin()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("single", 0, 1),
            InviteFixture.Invite("b", 2)
        );

        InviteFixture
            .Match(before, InviteFixture.Listing(InviteFixture.Invite("b", 2)))
            .ShouldBe(new InviteMatch.Found(InviteFixture.Invite("single", 0, 1), 1));
    }

    [Fact]
    public void AVanishedInviteWithMoreUsesLeft_IsNotACandidate()
    {
        var before = InviteFixture.Tracked(InviteFixture.Invite("five", 2, 5));

        InviteFixture.Match(before, InviteFixture.Listing()).ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void AGoneInviteWithOneUseLeft_IsFound_InsideTheWindow()
    {
        var before = InviteFixture.WithGone(
            InviteFixture.Tracked(InviteFixture.Invite("single", 0, 1)),
            "single",
            At.AddSeconds(-29)
        );

        InviteFixture
            .Match(before, InviteFixture.Listing())
            .ShouldBe(new InviteMatch.Found(InviteFixture.Invite("single", 0, 1), 1));
    }

    [Fact]
    public void AGoneInvite_IsForgotten_AtTheEndOfTheWindow()
    {
        var before = InviteFixture.WithGone(
            InviteFixture.Tracked(InviteFixture.Invite("single", 0, 1)),
            "single",
            At - InviteTracking.Window
        );

        InviteFixture.Match(before, InviteFixture.Listing()).ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void AGoneInvite_IsForgotten_PastTheWindow()
    {
        var before = InviteFixture.WithGone(
            InviteFixture.Tracked(
                InviteFixture.Invite("revoked", 0, 1),
                InviteFixture.Invite("used", 0, 1)
            ),
            "revoked",
            At.AddMinutes(-5)
        );

        InviteFixture
            .Match(before, InviteFixture.Listing())
            .ShouldBe(new InviteMatch.Found(InviteFixture.Invite("used", 0, 1), 1));
    }

    [Fact]
    public void AnExpiredInvite_IsNotACandidate()
    {
        var expired = InviteFixture.Invite(
            "old",
            0,
            1,
            expiry: new InviteExpiry.At(At.AddSeconds(-1))
        );
        var before = InviteFixture.Tracked(expired);

        InviteFixture.Match(before, InviteFixture.Listing()).ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void TwoCandidates_AreSeveral_InCodeOrder()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("b", 1),
            InviteFixture.Invite("a", 1)
        );

        InviteFixture
            .Match(
                before,
                InviteFixture.Listing(InviteFixture.Invite("b", 2), InviteFixture.Invite("a", 2))
            )
            .ShouldBe(
                new InviteMatch.Several([
                    InviteFixture.Invite("a", 2),
                    InviteFixture.Invite("b", 2),
                ])
            );
    }

    [Fact]
    public void TwoJoinsAtOnce_ListedAfterBoth_AreBothSeveral_AndAThirdListingFindsNone()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1)
        );
        var both = InviteFixture.Listing(
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2)
        );
        var several = new InviteMatch.Several([
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2),
        ]);

        var (first, afterFirst) = InviteTracking.Listed(before, both, At);
        var (second, afterSecond) = InviteTracking.Listed(Some(afterFirst), both, At.AddSeconds(1));
        var (third, _) = InviteTracking.Listed(Some(afterSecond), both, At.AddSeconds(2));

        first.ShouldBe(several);
        second.ShouldBe(several);
        third.ShouldBe(new InviteMatch.NoneFound());
        afterSecond.Leftover.IsNone.ShouldBeTrue();
    }

    [Fact]
    public void ThreeJoinsAtOnce_AreAllSeveral_AndTheFourthListingFindsNone()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1),
            InviteFixture.Invite("z", 1)
        );
        var all = InviteFixture.Listing(
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2),
            InviteFixture.Invite("z", 2)
        );
        var several = new InviteMatch.Several([
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2),
            InviteFixture.Invite("z", 2),
        ]);

        var state = before;
        var matches = Seq<InviteMatch>();
        for (var join = 0; join < 4; join++)
        {
            var (match, after) = InviteTracking.Listed(state, all, At);
            matches = matches.Add(match);
            state = Some(after);
        }

        matches.ShouldBe([several, several, several, new InviteMatch.NoneFound()]);
    }

    [Fact]
    public void AnExactMatch_LeavesNoLeftover()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1)
        );
        var listing = InviteFixture.Listing(
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 1)
        );

        var (_, after) = InviteTracking.Listed(before, listing, At);

        after.Leftover.IsNone.ShouldBeTrue();
        InviteTracking.Listed(Some(after), listing, At).Match.ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void TwoJoinsAtOnce_ComparedOutOfOrder_AreBothSeveral()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1)
        );
        var several = new InviteMatch.Several([
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2),
        ]);

        var (later, afterLater) = InviteTracking.Listed(
            before,
            InviteFixture.Listing(InviteFixture.Invite("x", 2), InviteFixture.Invite("y", 2)),
            At
        );
        var (earlier, _) = InviteTracking.Listed(
            Some(afterLater),
            InviteFixture.Listing(InviteFixture.Invite("x", 2), InviteFixture.Invite("y", 1)),
            At
        );

        later.ShouldBe(several);
        earlier.ShouldBe(several);
    }

    [Fact]
    public void TwoJoinsThroughOneInvite_AreBothThatInvite()
    {
        var before = InviteFixture.Tracked(InviteFixture.Invite("x", 1));
        var listing = InviteFixture.Listing(InviteFixture.Invite("x", 3));
        var found = new InviteMatch.Found(InviteFixture.Invite("x", 3), 3);

        var (first, after) = InviteTracking.Listed(before, listing, At);

        first.ShouldBe(found);
        InviteTracking.Listed(Some(after), listing, At).Match.ShouldBe(found);
    }

    [Fact]
    public void ALeftoverJoin_IsForgotten_AfterTheWindow()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1)
        );
        var both = InviteFixture.Listing(
            InviteFixture.Invite("x", 2),
            InviteFixture.Invite("y", 2)
        );

        var (_, after) = InviteTracking.Listed(before, both, At);

        InviteTracking
            .Listed(Some(after), both, At + InviteTracking.Window)
            .Match.ShouldBe(new InviteMatch.NoneFound());
    }

    [Fact]
    public void LeftoverJoins_Add_AndKeepEveryCandidate()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1),
            InviteFixture.Invite("z", 1)
        );

        var (_, afterFirst) = InviteTracking.Listed(
            before,
            InviteFixture.Listing(
                InviteFixture.Invite("x", 2),
                InviteFixture.Invite("y", 2),
                InviteFixture.Invite("z", 1)
            ),
            At
        );
        var (_, afterSecond) = InviteTracking.Listed(
            Some(afterFirst),
            InviteFixture.Listing(
                InviteFixture.Invite("x", 2),
                InviteFixture.Invite("y", 3),
                InviteFixture.Invite("z", 2)
            ),
            At
        );

        afterSecond.Leftover.ShouldBe(
            Some(
                new LeftoverJoins(
                    [
                        new InviteMatch.Found(InviteFixture.Invite("x", 2), 2),
                        new InviteMatch.Found(InviteFixture.Invite("y", 3), 3),
                        new InviteMatch.Found(InviteFixture.Invite("z", 2), 2),
                    ],
                    2,
                    At
                )
            )
        );
    }

    [Fact]
    public void CreatesAndDeletes_KeepTheLeftoverJoins()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("x", 1),
            InviteFixture.Invite("y", 1)
        );
        var (_, after) = InviteTracking.Listed(
            before,
            InviteFixture.Listing(InviteFixture.Invite("x", 2), InviteFixture.Invite("y", 2)),
            At
        );

        InviteTracking
            .Created(Some(after), InviteFixture.Invite("new"))
            .ShouldBeSome()
            .Leftover.ShouldBe(after.Leftover);
        InviteTracking
            .Deleted(Some(after), InviteCode.FromDiscord("x"), At)
            .After.ShouldBeSome()
            .Leftover.ShouldBe(after.Leftover);
        InviteTracking
            .Track(Some(after), InviteFixture.Listing(), At)
            .Leftover.ShouldBe(after.Leftover);
    }

    [Fact]
    public void ConsecutiveJoins_AreMatchedToTheirOwnInvites()
    {
        var before = InviteFixture.Tracked(
            InviteFixture.Invite("first"),
            InviteFixture.Invite("second")
        );

        var (firstMatch, afterFirst) = InviteTracking.Listed(
            before,
            InviteFixture.Listing(InviteFixture.Invite("first", 1), InviteFixture.Invite("second")),
            At
        );
        var (secondMatch, _) = InviteTracking.Listed(
            Some(afterFirst),
            InviteFixture.Listing(
                InviteFixture.Invite("first", 1),
                InviteFixture.Invite("second", 1)
            ),
            At
        );

        firstMatch.ShouldBe(new InviteMatch.Found(InviteFixture.Invite("first", 1), 1));
        secondMatch.ShouldBe(new InviteMatch.Found(InviteFixture.Invite("second", 1), 1));
    }

    [Fact]
    public void AnOlderListing_NeverMovesACountBack()
    {
        var before = InviteFixture.Tracked(InviteFixture.Invite("a", 5));

        var (match, after) = InviteTracking.Listed(
            before,
            InviteFixture.Listing(InviteFixture.Invite("a", 4)),
            At
        );

        match.ShouldBe(new InviteMatch.NoneFound());
        after
            .Invites.Find(InviteCode.FromDiscord("a"))
            .Map(tracked => tracked.Invite.Uses)
            .ShouldBe(Some(5));
    }

    [Fact]
    public void TheMatchedGoneInvite_IsDropped_AndOtherGoneOnesInTheWindowAreKept()
    {
        var before = InviteFixture.WithGone(
            InviteFixture.WithGone(
                InviteFixture.Tracked(
                    InviteFixture.Invite("used", 0, 1),
                    InviteFixture.Invite("revoked", 2)
                ),
                "used",
                At.AddSeconds(-1)
            ),
            "revoked",
            At.AddSeconds(-1)
        );

        var (_, after) = InviteTracking.Listed(before, InviteFixture.Listing(), At);

        after.Invites.Keys.Map(code => code.Value).ShouldBe(["revoked"]);
    }

    [Fact]
    public void AVanishedLiveInviteNotMatched_IsDropped()
    {
        var before = InviteFixture.Tracked(InviteFixture.Invite("five", 2, 5));

        var (_, after) = InviteTracking.Listed(before, InviteFixture.Listing(), At);

        after.Invites.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Track_ReplacesTheLiveInvites_AndKeepsGoneOnesInTheWindow()
    {
        var before = InviteFixture.WithGone(
            InviteFixture.Tracked(InviteFixture.Invite("gone", 0, 1), InviteFixture.Invite("old")),
            "gone",
            At.AddSeconds(-5)
        );

        var after = InviteTracking.Track(
            before,
            InviteFixture.Listing(InviteFixture.Invite("new")),
            At
        );

        after.Invites.Keys.Map(code => code.Value).ToSeq().Order().ShouldBe(["gone", "new"]);
        after
            .Invites.Find(InviteCode.FromDiscord("gone"))
            .ShouldBeSome()
            .ShouldBeOfType<TrackedInvite.Gone>();
    }

    [Fact]
    public void Created_AddsToATrackedGuild_AndNotToAnUntrackedOne()
    {
        InviteTracking.Created(None, InviteFixture.Invite("a")).IsNone.ShouldBeTrue();
        InviteTracking
            .Created(InviteFixture.Tracked(), InviteFixture.Invite("a"))
            .ShouldBeSome()
            .Invites.Find(InviteCode.FromDiscord("a"))
            .ShouldBe(Some<TrackedInvite>(new TrackedInvite.Live(InviteFixture.Invite("a"))));
    }

    [Fact]
    public void Deleted_MarksALiveInviteGone()
    {
        var (marked, after) = InviteTracking.Deleted(
            InviteFixture.Tracked(InviteFixture.Invite("a")),
            InviteCode.FromDiscord("a"),
            At
        );

        marked.ShouldBeTrue();
        after
            .ShouldBeSome()
            .Invites.Find(InviteCode.FromDiscord("a"))
            .ShouldBe(Some<TrackedInvite>(new TrackedInvite.Gone(InviteFixture.Invite("a"), At)));
    }

    [Fact]
    public void Deleted_OfAnUnknownCode_OrInAnUntrackedGuild_ChangesNothing()
    {
        var tracked = InviteFixture.Tracked(InviteFixture.Invite("a"));

        InviteTracking.Deleted(tracked, InviteCode.FromDiscord("b"), At).ShouldBe((false, tracked));
        InviteTracking
            .Deleted(None, InviteCode.FromDiscord("a"), At)
            .ShouldBe((false, Option<GuildInvites>.None));
    }
}

public sealed class InviteUsedTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedListing_CannotSee_EvenWithAVanityUrl(bool vanity) =>
        InviteUsed.Of(new Forbidden("no"), vanity).ShouldBeOfType<InviteUsed.CannotSee>();

    [Fact]
    public void NoMatch_IsVanityOnlyWithAVanityUrl()
    {
        InviteUsed.Of(new InviteMatch.NoneFound(), true).ShouldBeOfType<InviteUsed.Vanity>();
        InviteUsed.Of(new InviteMatch.NoneFound(), false).ShouldBeOfType<InviteUsed.Unknown>();
    }

    [Fact]
    public void AnUntrackedGuild_IsUnknown_EvenWithAVanityUrl() =>
        InviteUsed.Of(new InviteMatch.Untracked(), true).ShouldBeOfType<InviteUsed.Unknown>();

    [Fact]
    public void AFailedListing_IsUnknown_EvenWithAVanityUrl() =>
        InviteUsed.Of(new Unavailable("down"), true).ShouldBeOfType<InviteUsed.Unknown>();

    [Fact]
    public void AMatch_IsThatInvite() =>
        InviteUsed
            .Of(new InviteMatch.Found(InviteFixture.Invite("abc", 3, inviter: null), 4), true)
            .ShouldBe(
                new InviteUsed.Invite(InviteUrl.FromDiscord("https://discord.gg/abc"), 4, None)
            );

    [Fact]
    public void Several_KeepsTheFirstThree_AndTheCount() =>
        InviteUsed
            .Of(
                new InviteMatch.Several(
                    toSeq(new[] { "a", "b", "c", "d" }.Select(code => InviteFixture.Invite(code)))
                ),
                false
            )
            .ShouldBe(
                new InviteUsed.Several(
                    [
                        InviteUrl.FromDiscord("https://discord.gg/a"),
                        InviteUrl.FromDiscord("https://discord.gg/b"),
                        InviteUrl.FromDiscord("https://discord.gg/c"),
                    ],
                    4
                )
            );
}

public sealed class InviteEffectTests : UserLogEffectTestBase
{
    private static readonly InviteListing _listed = InviteFixture.Listing(
        InviteFixture.Invite("a", 2)
    );

    private async Task<InviteUsed> Used()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return (
            await Invites<GrimoireRuntime>.Used(Guild).RunAsync(this.Env.Runtime, linked.Env)
        ).ShouldSucceed();
    }

    [Fact]
    public async Task AJoin_ListsTheInvites_AndMatchesThemAgainstTheTrackedOnes()
    {
        this.Env.Invites.Track(Guild, InviteFixture.Listing(InviteFixture.Invite("a", 1)), At)
            .Run();
        this.Env.Discord.HasInvites(Guild, _listed);

        (await this.Used()).ShouldBe(
            new InviteUsed.Invite(
                InviteUrl.FromDiscord("https://discord.gg/a"),
                2,
                Username.FromDiscord("mod")
            )
        );
        this.Env.Invites.Of(Guild)
            .ShouldBeSome()
            .Invites.Find(InviteCode.FromDiscord("a"))
            .Map(tracked => tracked.Invite.Uses)
            .ShouldBe(Some(2));
    }

    [Fact]
    public async Task AJoin_InAnUntrackedGuild_IsUnknown_AndStartsTracking()
    {
        this.Env.Discord.HasInvites(Guild, _listed with { HasVanityUrl = true });

        (await this.Used()).ShouldBeOfType<InviteUsed.Unknown>();
        this.Env.Invites.Of(Guild).IsSome.ShouldBeTrue();
    }

    [Fact]
    public async Task ARefusedListing_CannotSee_AndUntracksTheGuild()
    {
        this.Env.Invites.Track(Guild, _listed, At).Run();
        this.Env.Discord.Fails(
            "Discord.GetInvites",
            FakeDiscord.MissingPermission(Guild, "Manage Server")
        );

        (await this.Used()).ShouldBeOfType<InviteUsed.CannotSee>();
        this.Env.Invites.Of(Guild).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task AnOutage_IsUnknown_Logged_AndLeavesTheStateAlone()
    {
        this.Env.Invites.Track(Guild, _listed, At).Run();
        this.Env.Discord.Fails("Discord.GetInvites", FakeDiscord.Outage());

        (await this.Used()).ShouldBeOfType<InviteUsed.Unknown>();
        this.Env.Log.Entries.ShouldContain(entry =>
            entry.Level == LogLevel.Warning
            && entry.Template.StartsWith("Could not tell which invite", StringComparison.Ordinal)
        );
        this.Env.Invites.Of(Guild).ShouldBe(Some(InviteTracking.Track(None, _listed, At)));
    }

    [Fact]
    public async Task Syncing_TracksTheListing()
    {
        this.Env.Discord.HasInvites(Guild, _listed);

        await this.Run(TrackInvites<GrimoireRuntime>.Guild(Guild));

        this.Env.Invites.Of(Guild).ShouldBe(Some(InviteTracking.Track(None, _listed, At)));
        this.Tag(UserLogTelemetry.InviteSync).ShouldBe(Some((object)"tracked"));
    }

    [Fact]
    public async Task Syncing_WithoutManageServer_UntracksTheGuild()
    {
        this.Env.Invites.Track(Guild, _listed, At).Run();
        this.Env.Discord.Fails(
            "Discord.GetInvites",
            FakeDiscord.MissingPermission(Guild, "Manage Server")
        );

        await this.Run(TrackInvites<GrimoireRuntime>.Guild(Guild));

        this.Env.Invites.Of(Guild).IsNone.ShouldBeTrue();
        this.Tag(UserLogTelemetry.InviteSync).ShouldBe(Some((object)"cannot_see"));
    }

    [Fact]
    public async Task Syncing_AGuildTheBotLeft_IsSkipped()
    {
        await this.Run(TrackInvites<GrimoireRuntime>.Guild(Guild));

        this.Env.Invites.Of(Guild).IsNone.ShouldBeTrue();
        this.Tag(UserLogTelemetry.InviteSync).ShouldBe(Some((object)"gone"));
    }

    [Fact]
    public async Task Syncing_ThroughAnOutage_Fails_AndLeavesTheGuildAsItWas()
    {
        this.Env.Invites.Track(Guild, InviteFixture.Listing(InviteFixture.Invite("old")), At).Run();
        this.Env.Discord.Fails("Discord.GetInvites", FakeDiscord.Outage());

        (await this.Attempt(TrackInvites<GrimoireRuntime>.Guild(Guild))).IsFail.ShouldBeTrue();
        this.Env.Invites.Of(Guild).ShouldBe(InviteFixture.Tracked(InviteFixture.Invite("old")));
    }

    [Fact]
    public async Task ADelete_MarksTheInviteGoneAtTheEventsTime()
    {
        this.Env.Invites.Track(Guild, _listed, At).Run();

        await this.Run(TrackInvites<GrimoireRuntime>.Deleted(Guild, InviteCode.FromDiscord("a")));

        this.Env.Invites.Of(Guild)
            .ShouldBeSome()
            .Invites.Find(InviteCode.FromDiscord("a"))
            .ShouldBe(
                Some<TrackedInvite>(new TrackedInvite.Gone(InviteFixture.Invite("a", 2), At))
            );
        this.Tag(UserLogTelemetry.InviteDeleted).ShouldBe(Some((object)"tracked"));
        this.Entries.ShouldNotContain(entry => entry.Contains("Audit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACreatedInvite_IsTracked_AndMatchedWhenUsed()
    {
        this.Env.Invites.Track(Guild, InviteFixture.Listing(), At).Run();
        this.Env.Discord.HasInvites(Guild, InviteFixture.Listing(InviteFixture.Invite("fresh", 1)));

        await this.Run(
            InviteTracker<GrimoireRuntime>.Created(Guild, InviteFixture.Invite("fresh"))
        );

        this.Env.Invites.Of(Guild)
            .ShouldBeSome()
            .Invites.ContainsKey(InviteCode.FromDiscord("fresh"))
            .ShouldBeTrue();
        (await this.Used()).ShouldBe(
            new InviteUsed.Invite(
                InviteUrl.FromDiscord("https://discord.gg/fresh"),
                1,
                Username.FromDiscord("mod")
            )
        );
    }

    [Fact]
    public async Task ADelete_InAnUntrackedGuild_ChangesNothing()
    {
        await this.Run(TrackInvites<GrimoireRuntime>.Deleted(Guild, InviteCode.FromDiscord("a")));

        this.Env.Invites.Of(Guild).IsNone.ShouldBeTrue();
        this.Tag(UserLogTelemetry.InviteDeleted).ShouldBe(Some((object)"untracked"));
    }
}

public sealed class GuildStatusTests
{
    private static readonly DateTimeOffset _epoch = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(0, "Casting protective wards on 0 servers")]
    [InlineData(1, "Casting protective wards on 1 server")]
    [InlineData(2, "Casting protective wards on 2 servers")]
    public void TheText_CountsServers(int servers, string text) =>
        ShowGuildStatus.Text(servers, _epoch).ShouldBe(text);

    [Fact]
    public void ThePhrase_ChangesEveryInterval() =>
        ShowGuildStatus.Text(6, _epoch + ShowGuildStatus.Every).ShouldBe("Scrying into 6 servers");

    [Fact]
    public void ThePhrase_HoldsWithinAnInterval() =>
        ShowGuildStatus.Slot(_epoch + ShowGuildStatus.Every - TimeSpan.FromSeconds(1)).ShouldBe(0);

    [Fact]
    public void ThePhrases_WrapAround() =>
        ShowGuildStatus
            .Slot(_epoch + (ShowGuildStatus.Every * ShowGuildStatus.Phrases.Count))
            .ShouldBe(0);

    [Fact]
    public void EveryPhrase_FitsACustomStatus() =>
        ShowGuildStatus
            .Phrases.Map(phrase => phrase("1000000 servers").Length)
            .ForAll(length => length <= 128)
            .ShouldBeTrue();

    [Fact]
    public async Task Show_ShowsTheNumberOfJoinedGuilds()
    {
        var env = new TestEnv();
        env.Discord.Guilds = Some(Seq(Guild, new GuildId(11)));
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        (
            await ShowGuildStatus<GrimoireRuntime>.Show.RunAsync(env.Runtime, linked.Env)
        ).ShouldSucceed();

        env.Discord.Statuses.ShouldBe([ShowGuildStatus.Text(2, env.Clock.Now)]);
    }

    [Fact]
    public async Task TheRotation_ShowsTheStatusOnceDownloaded()
    {
        var env = new TestEnv();
        env.Discord.Guilds = Some(Seq(Guild));
        using var worker = new GuildStatusRotation(env.Env);

        await worker.RunTickAsync(TestContext.Current.CancellationToken);

        env.Discord.Statuses.ShouldBe([ShowGuildStatus.Text(1, env.Clock.Now)]);
    }

    [Fact]
    public async Task TheRotation_WaitsForTheGuildDownload()
    {
        var env = new TestEnv();
        env.Discord.Downloaded = false;
        using var worker = new GuildStatusRotation(env.Env);

        await worker.RunTickAsync(TestContext.Current.CancellationToken);

        env.Discord.Statuses.ShouldBeEmpty();
    }
}
