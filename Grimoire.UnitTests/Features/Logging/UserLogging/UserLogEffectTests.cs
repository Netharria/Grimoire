// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.UserLogging.UserLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

/// <summary>A runtime whose clock is at <see cref="CallFixture.At" />, with every log on.</summary>
public abstract class UserLogEffectTestBase
{
    protected UserLogEffectTestBase()
    {
        Env.Clock.Advance(At - TestEnv.Start);
    }

    protected TestEnv Env { get; } = new();

    protected Seq<string> Entries => Env.Journal.Entries;

    protected Seq<string> DbCalls =>
        Entries.Filter(entry => entry.StartsWith("db ", StringComparison.Ordinal));

    protected Seq<GuildLogType> Posted => Env.GuildLog.Sent.Map(message => message.Type);

    protected async Task Run(Eff<GrimoireRuntime, Unit> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        (await Traced(effect).RunAsync(Env.Runtime, linked.Env)).ShouldSucceed();
    }

    protected async Task<Fin<Unit>> Attempt(Eff<GrimoireRuntime, Unit> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await Traced(effect).RunAsync(Env.Runtime, linked.Env);
    }

    protected void Known(StoredProfile stored, GuildId? guild = null) =>
        Env.KnownProfiles.Fill(guild ?? Guild, [(TheMember, stored)]).Run();

    protected void Writes() =>
        Env.Database.Affects(UserLogSql.LockName, 1).Affects(UserLogSql.RecordName, 1);

    protected Option<object> Tag(string name) =>
        Env.Telemetry.Spans.Choose(span => span.Tagged.Find(name)).Head;

    private static Eff<GrimoireRuntime, Unit> Traced(Eff<GrimoireRuntime, Unit> effect) =>
        Telemetry<GrimoireRuntime>.Span(Operation.Event("Probe", Guild), effect);
}

public sealed class LogProfileChangeTests : UserLogEffectTestBase
{
    private Task Update(MemberProfile profile) =>
        Run(LogProfileChange<GrimoireRuntime>.Run(profile));

    [Fact]
    public async Task ARoleChange_OfAKnownMember_MakesNoQuery()
    {
        Known(Stored());

        await Update(Profile());

        DbCalls.ShouldBeEmpty();
        Posted.ShouldBeEmpty();
        Tag(UserLogTelemetry.UserChanges).ShouldBe(Some((object)"none"));
        Tag(UserLogTelemetry.UserCache).ShouldBe(Some((object)"hit"));
    }

    [Fact]
    public async Task AMiss_ReadsOnce_AndFillsTheCache()
    {
        Env.Database.Returns(UserLogSql.LatestName, Row(Stored()));

        await Update(Profile());
        await Update(Profile());

        DbCalls.ShouldBe([$"db {UserLogSql.LatestName}"]);
        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
        Tag(UserLogTelemetry.UserCache).ShouldBe(Some((object)"miss"));
    }

    [Fact]
    public async Task ANicknameChange_IsRecordedUnderTheLock_ThenLogged()
    {
        Known(Stored());
        Writes();

        await Update(Profile(displayName: "nick", hasNickname: true));

        Entries
            .Filter(entry =>
                entry is "begin" or "commit" || entry.StartsWith("db ", StringComparison.Ordinal)
            )
            .ShouldBe([
                "begin",
                $"db {UserLogSql.LockName}",
                $"db {UserLogSql.RecordName}",
                "commit",
            ]);
        Posted.ShouldBe([GuildLogType.NicknameUpdated]);
        Env.KnownProfiles.Peek(Guild, TheMember)
            .ShouldBe(Some(StoredProfile.Of(Profile(displayName: "nick", hasNickname: true))));
        Tag(UserLogTelemetry.UserChanges).ShouldBe(Some((object)"display_name"));
    }

    [Fact]
    public async Task AUsernameChange_SeenInTwoGuilds_IsLoggedInBoth_InEitherOrder()
    {
        var other = new GuildId(11);
        Known(Stored(), Guild);
        Known(Stored(), other);
        Writes();

        await Update(Profile("user2", guild: other));
        Env.Clock.Advance(TimeSpan.FromMinutes(5));
        await Update(Profile("user2"));

        Env.GuildLog.Sent.Map(message => (message.Guild, message.Type))
            .ShouldBe([
                (other, GuildLogType.UsernameUpdated),
                (Guild, GuildLogType.UsernameUpdated),
            ]);
    }

    [Fact]
    public async Task TheSameChangeTwice_IsLoggedOnce()
    {
        Known(Stored());
        Writes();

        await Update(Profile(avatar: "new"));
        await Update(Profile(avatar: "new"));

        Posted.ShouldBe([GuildLogType.AvatarUpdated]);
    }

    [Fact]
    public async Task AFailedWrite_LeavesTheCacheEntry_SoTheNextUpdateLogs()
    {
        Known(Stored());
        Env.Database.Affects(UserLogSql.LockName, 1)
            .Affects(UserLogSql.RecordName, 1)
            .Fails(UserLogSql.RecordName, new Unavailable("down"), 1);

        (await Attempt(LogProfileChange<GrimoireRuntime>.Run(Profile("user2"))))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
        Posted.ShouldBeEmpty();

        await Update(Profile("user2"));

        Posted.ShouldBe([GuildLogType.UsernameUpdated]);
    }

    [Fact]
    public async Task WithTheLogOff_TheChangeIsRecorded_ButNothingIsBuilt()
    {
        Known(Stored());
        Writes();
        Env.GuildLog.Logged = false;

        await Update(Profile(avatar: "new"));

        DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        Posted.ShouldBeEmpty();
        Entries.ShouldNotContain(entry =>
            entry.StartsWith("attachments", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ANewAvatar_IsDownloadedAndAttached()
    {
        Known(Stored());
        Writes();
        Env.Attachments.Answers(
            UserAvatar("new"),
            new AttachmentDownload.Downloaded("new.png", new byte[] { 1, 2, 3 })
        );

        await Update(Profile(avatar: "new"));

        var message = Env.GuildLog.Sent.Single().Message;
        message.Files.Count.ShouldBe(1);
        message.Embeds[0].Thumbnail!.Url!.ToString().ShouldBe(UserAvatar("abc"));
    }

    [Fact]
    public async Task AFirstValue_IsRecordedQuietly()
    {
        Env.Database.Returns(
            UserLogSql.LatestName,
            Row(Stored(displayName: new StoredDisplayName.LegacyNoNickname()))
        );
        Writes();

        await Update(Profile());

        DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        Posted.ShouldBeEmpty();
        Tag(UserLogTelemetry.UserSilent).ShouldBe(Some((object)"display_name"));
    }
}

public sealed class RecordJoinTests : UserLogEffectTestBase
{
    [Fact]
    public async Task ARejoinAfterAUsernameChange_StoresItQuietly_AndLogsTheJoin()
    {
        Env.Database.Returns(UserLogSql.LatestName, Row(Stored("old")));
        Writes();
        Env.Invites.Track(Guild, new InviteListing([], true), At).Run();
        Env.Discord.HasInvites(Guild, new InviteListing([], true));

        await Run(RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5)));

        DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        Posted.ShouldBe([GuildLogType.UserJoined]);
        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(StoredProfile.Of(Profile())));
        Tag(UserLogTelemetry.JoinInvite).ShouldBe(Some((object)"vanity"));
    }

    [Fact]
    public async Task WithTheJoinLogOff_HistoryIsStored_AndTheInvitesAreNotRead()
    {
        Env.Database.Returns(UserLogSql.LatestName, Row(Stored(null) with { Avatar = None }));
        Writes();
        Env.GuildLog.Logged = false;

        await Run(RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5)));

        DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        Entries.ShouldNotContain("discord Discord.GetInvites");
        Entries.ShouldNotContain("invites Listed");
    }

    [Fact]
    public async Task AJoinWithNothingNew_WritesNothing()
    {
        Env.Database.Returns(UserLogSql.LatestName, Row(Stored()));

        await Run(RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5)));

        DbCalls.ShouldBe([$"db {UserLogSql.LatestName}"]);
    }
}

public sealed class LogLeaveTests : UserLogEffectTestBase
{
    [Fact]
    public async Task ALeave_ForgetsTheMember_AndIsLogged()
    {
        Known(Stored());

        await Run(
            LogLeave<GrimoireRuntime>.Run(
                new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, [], 4)
            )
        );

        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(None);
        Posted.ShouldBe([GuildLogType.UserLeft]);
        DbCalls.ShouldBeEmpty();
    }
}

public sealed class SyncProfilesTests : UserLogEffectTestBase
{
    private static readonly GuildId _second = new(11);

    private static UserLogSql.LatestOfRow OfRow(StoredProfile stored) =>
        new(
            (long)TheMember.Value,
            stored.Username,
            stored.DisplayName is not StoredDisplayName.Missing,
            stored.DisplayName is StoredDisplayName.Name(var name) ? Some(name) : None,
            stored.Avatar
        );

    [Fact]
    public async Task OneGuildFailing_StillSyncsTheNext()
    {
        Env.Database.Returns<UserLogSql.LatestOfRow>(UserLogSql.LatestOfName, _ =>
                [OfRow(Stored("old"))]
            )
            .Fails(UserLogSql.LatestOfName, new Unavailable("down"), 1)
            .Returns(UserLogSql.RecordManyName, new UserLogSql.RecordedCounts(1, 0, 0));

        await Run(
            SyncProfiles<GrimoireRuntime>.Run([
                new GuildMembers(Guild, [Profile()]),
                new GuildMembers(_second, [Profile(guild: _second)]),
            ])
        );

        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(None);
        Env.KnownProfiles.Peek(_second, TheMember).ShouldBe(Some(Stored()));
        Env.Log.Entries.ShouldContain(entry =>
            entry.Template.StartsWith("Could not sync", StringComparison.Ordinal)
        );
        Tag(UserLogTelemetry.SyncUsernames).ShouldBe(Some((object)1));
        Posted.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSummary_AddsUpEveryGuild()
    {
        Env.Database.Returns(UserLogSql.LatestOfName, OfRow(Stored("old")))
            .Returns(UserLogSql.RecordManyName, new UserLogSql.RecordedCounts(1, 2, 3));

        await Run(
            SyncProfiles<GrimoireRuntime>.Run([
                new GuildMembers(Guild, [Profile()]),
                new GuildMembers(_second, [Profile(guild: _second)]),
            ])
        );

        Tag(UserLogTelemetry.SyncMembers).ShouldBe(Some((object)2));
        Tag(UserLogTelemetry.SyncUsernames).ShouldBe(Some((object)2));
        Tag(UserLogTelemetry.SyncDisplayNames).ShouldBe(Some((object)4));
        Tag(UserLogTelemetry.SyncAvatars).ShouldBe(Some((object)6));
    }

    [Fact]
    public async Task NothingNew_WritesNothing_ButFillsTheCache()
    {
        Env.Database.Returns(UserLogSql.LatestOfName, OfRow(Stored()));

        await Run(SyncProfiles<GrimoireRuntime>.Run([new GuildMembers(Guild, [Profile()])]));

        DbCalls.ShouldBe([$"db {UserLogSql.LatestOfName}"]);
        Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
    }

    [Fact]
    public void Writes_KeepOnlyTheMembersThatDiffer()
    {
        var other = Profile() with { User = new UserId(41) };
        var stored = HashMap((TheMember, Stored()), (new UserId(41), Stored("old")));

        var writes = SyncProfiles<GrimoireRuntime>.Writes(
            new GuildMembers(Guild, [Profile(), other]),
            stored
        );

        writes
            .Map(write => (write.Profile.User, write.Fields))
            .ShouldBe([(new UserId(41), Seq(ProfileField.Username))]);
    }

    [Fact]
    public void Writes_OfAMemberWithNoRows_RecordsEverything()
    {
        var writes = SyncProfiles<GrimoireRuntime>.Writes(
            new GuildMembers(Guild, [Profile()]),
            HashMap<UserId, StoredProfile>()
        );

        writes
            .Single()
            .Fields.ShouldBe([
                ProfileField.Username,
                ProfileField.DisplayName,
                ProfileField.Avatar,
            ]);
    }
}

public sealed class KnownProfilesTests
{
    [Fact]
    public void Claim_ReplacesOnlyWhatItExpected()
    {
        var profiles = new LiveKnownProfilesIO();
        var recorded = Stored("new");

        profiles.Claim(Guild, TheMember, None, Stored()).Run().ShouldBeTrue();
        profiles.Claim(Guild, TheMember, None, recorded).Run().ShouldBeFalse();
        profiles.Claim(Guild, TheMember, Stored(), recorded).Run().ShouldBeTrue();
        profiles.Find(Guild, TheMember).Run().ShouldBe(Some(recorded));
    }

    [Fact]
    public async Task TwoClaimsOfTheSameChange_OnlyOneWins()
    {
        var profiles = new LiveKnownProfilesIO();
        profiles.Fill(Guild, [(TheMember, Stored())]).Run();

        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 32)
                .Select(_ =>
                    Task.Run(
                        () => profiles.Claim(Guild, TheMember, Stored(), Stored("new")).Run(),
                        TestContext.Current.CancellationToken
                    )
                )
        );

        results.Count(claimed => claimed).ShouldBe(1);
    }

    [Fact]
    public void Fill_KeepsAnEntryALaterUpdateSet()
    {
        var profiles = new LiveKnownProfilesIO();
        profiles.Claim(Guild, TheMember, None, Stored("newer")).Run();

        profiles.Fill(Guild, [(TheMember, Stored()), (new UserId(41), Stored())]).Run();

        profiles.Find(Guild, TheMember).Run().ShouldBe(Some(Stored("newer")));
        profiles.Count.ShouldBe(2);
    }

    [Fact]
    public void ForgetGuild_RemovesOnlyThatGuild()
    {
        var profiles = new LiveKnownProfilesIO();
        profiles.Fill(Guild, [(TheMember, Stored())]).Run();
        profiles.Fill(new GuildId(11), [(TheMember, Stored())]).Run();

        profiles.ForgetGuild(Guild).Run();

        profiles.Find(Guild, TheMember).Run().ShouldBe(None);
        profiles.Find(new GuildId(11), TheMember).Run().ShouldBe(Some(Stored()));
    }

    [Fact]
    public void Forget_RemovesOnlyThatMember()
    {
        var profiles = new LiveKnownProfilesIO();
        profiles.Fill(Guild, [(TheMember, Stored()), (new UserId(41), Stored())]).Run();

        profiles.Forget(Guild, TheMember).Run();

        profiles.Count.ShouldBe(1);
    }
}
