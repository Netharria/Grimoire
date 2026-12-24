// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Leaderboard;

/// <summary>How a ranked member is named.</summary>
public sealed class LeaderboardNameTests
{
    private static readonly UserId _user = new(40);

    [Theory]
    [InlineData("Shown", "stored", "Shown (stored)", MemberNameKind.DisplayAndUsername)]
    [InlineData("same", "same", "same", MemberNameKind.DisplayAndUsername)]
    [InlineData("Same", "same", "Same (same)", MemberNameKind.DisplayAndUsername)]
    [InlineData("Shown", null, "Shown", MemberNameKind.Display)]
    [InlineData(null, "stored", "stored", MemberNameKind.Username)]
    [InlineData("  ", "stored", "stored", MemberNameKind.Username)]
    [InlineData("Shown", "", "Shown", MemberNameKind.Display)]
    [InlineData(null, null, "<@40>", MemberNameKind.Mention)]
    [InlineData(" ", " ", "<@40>", MemberNameKind.Mention)]
    [InlineData("Old Name", "deleted_user_5a1b", MemberName.Deleted, MemberNameKind.Deleted)]
    public void Names(string? display, string? username, string text, MemberNameKind kind) =>
        MemberName.Of(Optional(display), Optional(username), _user).ShouldBe((text, kind));

    [Fact]
    public void MarkdownInANameShowsAsTyped() =>
        MemberName
            .Of(Some("*bold*"), Some("under_score"), _user)
            .Text.ShouldBe(@"\*bold\* (under\_score)");
}

/// <summary>Where a page starts.</summary>
public sealed class LeaderboardWindowTests
{
    [Theory]
    [InlineData(100, null, 1)]
    [InlineData(100, 1, 1)]
    [InlineData(100, 5, 1)]
    [InlineData(100, 6, 1)]
    [InlineData(100, 7, 2)]
    [InlineData(100, 50, 45)]
    [InlineData(100, 95, 86)]
    [InlineData(100, 100, 86)]
    [InlineData(21, 21, 7)]
    [InlineData(21, 11, 6)]
    [InlineData(10, 10, 1)]
    public void FirstRank(long total, int? centre, long first) =>
        LeaderboardWindow.Of(total, Optional(centre).Map(rank => (long)rank)).ShouldBe(first);
}

/// <summary>Reading the text form and checking the request.</summary>
public sealed class LeaderboardRequestTests
{
    private static readonly UserId _named = new(123_456_789_012_345_678);

    private static Invocation Text => Slash("Leaderboard") with { Kind = InvocationKind.Text };

    [Theory]
    [InlineData("", LeaderboardOption.Top)]
    [InlineData("  ", LeaderboardOption.Top)]
    [InlineData("me", LeaderboardOption.Me)]
    [InlineData("ME", LeaderboardOption.Me)]
    [InlineData("<@123456789012345678>", LeaderboardOption.User)]
    [InlineData("<@!123456789012345678>", LeaderboardOption.User)]
    [InlineData("123456789012345678", LeaderboardOption.User)]
    public void ReadsAWord(string word, LeaderboardOption option)
    {
        var lead = LeaderboardText.Read(word);

        lead.Unreadable.ShouldBeFalse();
        lead.Option.ShouldBe(option);
        lead.User.ShouldBe(option == LeaderboardOption.User ? Some(_named) : None);
    }

    [Theory]
    [InlineData("top")]
    [InlineData("user")]
    [InlineData("<@12345>")]
    [InlineData("<#123456789012345678>")]
    [InlineData("1234567890123456789012")]
    [InlineData("someone")]
    public void AnythingElse_IsUnreadable(string word) =>
        LeaderboardText.Read(word).Unreadable.ShouldBeTrue();

    [Fact]
    public void Top_IgnoresAGivenUser() =>
        LeaderboardRequest
            .Validate(Slash("Leaderboard"), new LeaderboardInput(LeaderboardLead.Top, Some(_named)))
            .ShouldSucceed()
            .Centre.ShouldBe(None);

    [Fact]
    public void Me_IsTheInvoker() =>
        LeaderboardRequest
            .Validate(Text, new LeaderboardInput(LeaderboardText.Read("me"), None))
            .ShouldSucceed()
            .Centre.ShouldBe(Some(Moderator));

    [Fact]
    public void User_FromText() =>
        LeaderboardRequest
            .Validate(Text, new LeaderboardInput(LeaderboardText.Read($"<@{_named}>"), None))
            .ShouldSucceed()
            .Centre.ShouldBe(Some(_named));

    [Fact]
    public void User_FromSlash() =>
        LeaderboardRequest
            .Validate(
                Slash("Leaderboard"),
                new LeaderboardInput(
                    new LeaderboardLead(LeaderboardOption.User, None, false),
                    Some(_named)
                )
            )
            .ShouldSucceed()
            .Centre.ShouldBe(Some(_named));

    [Fact]
    public void User_WithNone_IsRefused() =>
        LeaderboardRequest
            .Validate(
                Slash("Leaderboard"),
                new LeaderboardInput(new LeaderboardLead(LeaderboardOption.User, None, false), None)
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(LeaderboardRequest.UserMissing);

    [Fact]
    public void OutsideAServer_IsRefused() =>
        LeaderboardRequest
            .Validate(
                Slash("Leaderboard") with
                {
                    Guild = None,
                },
                new LeaderboardInput(LeaderboardLead.Top, None)
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("This command only works in a server.");

    [Fact]
    public void UnreadableText_IsRefused_WithTheForms() =>
        LeaderboardRequest
            .Validate(Text, new LeaderboardInput(LeaderboardText.Read("top"), None))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(LeaderboardRequest.Unreadable);

    [Fact]
    public void TheSpanNamesTheChoice_NeverTheUser()
    {
        LeaderboardText
            .Read($"<@{_named}>")
            .SpanTags.Map(tag => tag.ToString())
            .ShouldNotContain(tag => tag.Contains(_named.ToString(), StringComparison.Ordinal));
        LeaderboardText.Read("top").SpanTags.Count.ShouldBe(1);
    }
}

/// <summary>Who sees the reply.</summary>
public sealed class UserCommandPrivacyTests
{
    private static readonly ChannelId _botCommands = new(77);

    [Theory]
    [InlineData(true, 20, null, true)]
    [InlineData(true, 20, 77, true)]
    [InlineData(false, 77, 77, true)]
    [InlineData(false, 20, 77, false)]
    [InlineData(false, 20, null, false)]
    public void Decides(bool moderator, ulong channel, int? allowed, bool isPublic) =>
        UserCommandPrivacy
            .Decide(
                moderator,
                new ChannelId(channel),
                Optional(allowed).Map(id => new ChannelId((ulong)id))
            )
            .ShouldBe(isPublic ? Privacy.Public : Privacy.Private);

    [Fact]
    public async Task AModerator_IsPublic_WithoutReadingSettings()
    {
        var env = new TestEnv();
        env.Settings.Fails<GeneralConfig>(Error.New("down"));

        (
            await env.Run(
                UserCommandPrivacy<GrimoireRuntime>.Of(
                    Slash("Level") with
                    {
                        Permissions = new DiscordPermissions(DiscordPermission.ManageMessages),
                    }
                )
            )
        )
            .ShouldSucceed()
            .ShouldBe(Privacy.Public);
    }

    [Fact]
    public async Task AMember_InTheUserCommandChannel_IsPublic()
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, GeneralConfig.Empty with { UserCommandChannel = _botCommands });

        (
            await env.Run(
                UserCommandPrivacy<GrimoireRuntime>.Of(
                    Slash("Level") with
                    {
                        Channel = _botCommands,
                    }
                )
            )
        )
            .ShouldSucceed()
            .ShouldBe(Privacy.Public);
        (await env.Run(UserCommandPrivacy<GrimoireRuntime>.Of(Slash("Level"))))
            .ShouldSucceed()
            .ShouldBe(Privacy.Private);
    }
}

/// <summary><c>/Leaderboard</c> against the fake runtime.</summary>
public sealed class ShowLeaderboardTests
{
    private readonly TestEnv _env = new();

    private Seq<string> NameKinds =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.LeaderboardNames)
            .Choose(count =>
                count.Tags.Find(LevelingTelemetry.LeaderboardName).Map(value => (string)value)
            );

    private static LeaderboardRequest Request(
        LeaderboardLead lead,
        Option<UserId> user = default
    ) =>
        LeaderboardRequest
            .Validate(Slash("Leaderboard"), new LeaderboardInput(lead, user))
            .ShouldSucceed();

    [Fact]
    public async Task TheTop_ShowsNamedLines_AndCountsEachName()
    {
        this._env.Database.Returns(
            LeaderboardSql.FindName,
            new LeaderboardSql.Position(5, null, At)
        );
        this._env.Database.Returns(
            LeaderboardSql.PageName,
            new LeaderboardSql.Row(1, new UserId(41), 30, "Shown", "stored"),
            new LeaderboardSql.Row(2, new UserId(42), 20, null, "only"),
            new LeaderboardSql.Row(3, new UserId(43), 10, null, null),
            new LeaderboardSql.Row(4, new UserId(44), 5, "Nick", null),
            new LeaderboardSql.Row(5, new UserId(45), 1, "Old", "deleted_user_9f")
        );

        var reply = await this
            ._env.Run(ShowLeaderboard<GrimoireRuntime>.Run(Request(LeaderboardLead.Top)))
            .ShouldSucceed();

        var embed = reply.Embed;
        embed.Title.ShouldBe("Leaderboard");
        embed.Description.ShouldBe(
            string.Join(
                '\n',
                "**1** Shown (stored) **XP:** 30",
                "**2** only **XP:** 20",
                "**3** <@43> **XP:** 10",
                "**4** Nick **XP:** 5",
                "**5** Deleted User **XP:** 1"
            )
        );
        embed.Footer!.Text.ShouldBe("Total Users 5 · Ranks updated");
        embed.Timestamp.ShouldBe(At);
        this.NameKinds.ShouldBe([
            "display_and_username",
            "username",
            "mention",
            "display",
            "deleted",
        ]);
    }

    [Fact]
    public async Task AMemberNotRanked_IsNotFound_AndNoPageIsRead()
    {
        this._env.Database.Returns(
            LeaderboardSql.FindName,
            new LeaderboardSql.Position(3, null, At)
        );

        (
            await this._env.Run(
                ShowLeaderboard<GrimoireRuntime>.Run(
                    Request(
                        new LeaderboardLead(LeaderboardOption.User, None, false),
                        Some(new UserId(99))
                    )
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe(ShowLeaderboard<GrimoireRuntime>.NotRanked);
        this._env.Database.Calls.Map(call => call.Name).ShouldBe([LeaderboardSql.FindName]);
    }

    [Fact]
    public async Task ARankedMember_ReadsThePageAroundThem()
    {
        this._env.Database.Returns(
            LeaderboardSql.FindName,
            new LeaderboardSql.Position(100, 50, At)
        );
        this._env.Database.Returns(
            LeaderboardSql.PageName,
            new LeaderboardSql.Row(45, new UserId(41), 9, null, "a")
        );

        await this
            ._env.Run(
                ShowLeaderboard<GrimoireRuntime>.Run(
                    Request(
                        new LeaderboardLead(LeaderboardOption.User, None, false),
                        Some(new UserId(41))
                    )
                )
            )
            .ShouldSucceed();

        var page = this
            ._env.Database.Calls.Single(call => call.Name == LeaderboardSql.PageName)
            .Parameters!;
        page.GetType().GetProperty("First")!.GetValue(page).ShouldBe(45L);
    }

    [Fact]
    public async Task AGuildWithNoRanks_HasNoRefreshTime()
    {
        this._env.Database.Returns(
            LeaderboardSql.FindName,
            new LeaderboardSql.Position(0, null, null)
        );
        this._env.Database.Returns<LeaderboardSql.Row>(LeaderboardSql.PageName);

        var embed = (
            await this
                ._env.Run(ShowLeaderboard<GrimoireRuntime>.Run(Request(LeaderboardLead.Top)))
                .ShouldSucceed()
        ).Embed;

        embed.Footer!.Text.ShouldBe("Total Users 0");
        embed.Timestamp.ShouldBeNull();
    }
}

/// <summary>The refresh worker against the fake runtime.</summary>
public sealed class LeaderboardRefreshTests
{
    [Fact]
    public void TheRefresh_LetsReadersKeepTheOldRanksMeanwhile() =>
        LeaderboardSql
            .Refresh()
            .Text.ShouldStartWith("REFRESH MATERIALIZED VIEW CONCURRENTLY leaderboard_view;");

    [Fact]
    public async Task EachTick_RefreshesTheView()
    {
        var env = new TestEnv();
        env.Database.Affects(LeaderboardSql.RefreshName, 0);

        await new LeaderboardRefresh(env.Env).RunTickAsync(CancellationToken.None);

        env.Database.Calls.Map(call => call.Name).ShouldBe([LeaderboardSql.RefreshName]);
    }

    [Fact]
    public async Task A_tick_refreshes_the_ranks_as_one_item()
    {
        var env = new TestEnv();
        env.Database.Affects(LeaderboardSql.RefreshName, 1);
        using var worker = new LeaderboardRefresh(env.Env);

        await worker.RunTickAsync(CancellationToken.None);

        env.Database.Calls.Map(call => call.Name).ShouldBe([LeaderboardSql.RefreshName]);
        env.Telemetry.Spans.Single(span => span.Operation.Kind is OperationKind.WorkerItem)
            .Operation.Tags.Find(TelemetryNames.WorkerItem)
            .ShouldBe(Some((object)"leaderboard"));
    }
}
