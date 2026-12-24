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
        this.Env.Clock.Advance(At - TestEnv.Start);
    }

    protected TestEnv Env { get; } = new();

    protected Seq<string> Entries => this.Env.Journal.Entries;

    protected Seq<string> DbCalls =>
        this.Entries.Filter(entry => entry.StartsWith("db ", StringComparison.Ordinal));

    protected Seq<GuildLogType> Posted => this.Env.GuildLog.Sent.Map(message => message.Type);

    protected async Task Run(Eff<GrimoireRuntime, Unit> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        (await Traced(effect).RunAsync(this.Env.Runtime, linked.Env)).ShouldSucceed();
    }

    protected async Task<Fin<Unit>> Attempt(Eff<GrimoireRuntime, Unit> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await Traced(effect).RunAsync(this.Env.Runtime, linked.Env);
    }

    protected void Known(StoredProfile stored, GuildId? guild = null) =>
        this.Env.KnownProfiles.Fill(guild ?? Guild, [(TheMember, stored)]).Run();

    protected void Writes() =>
        this.Env.Database.Affects(UserLogSql.LockName, 1).Affects(UserLogSql.RecordName, 1);

    protected Option<object> Tag(string name) =>
        this.Env.Telemetry.Spans.Choose(span => span.Tagged.Find(name)).Head;

    private static Eff<GrimoireRuntime, Unit> Traced(Eff<GrimoireRuntime, Unit> effect) =>
        Telemetry<GrimoireRuntime>.Span(Operation.Event("Probe", Guild), effect);
}

public sealed class LogProfileChangeTests : UserLogEffectTestBase
{
    private Task Update(MemberProfile profile) =>
        this.Run(LogProfileChange<GrimoireRuntime>.Run(profile));

    [Fact]
    public async Task ARoleChange_OfAKnownMember_MakesNoQuery()
    {
        this.Known(Stored());

        await this.Update(Profile());

        this.DbCalls.ShouldBeEmpty();
        this.Posted.ShouldBeEmpty();
        this.Tag(UserLogTelemetry.UserChanges).ShouldBe(Some((object)"none"));
        this.Tag(UserLogTelemetry.UserCache).ShouldBe(Some((object)"hit"));
    }

    [Fact]
    public async Task AMiss_ReadsOnce_AndFillsTheCache()
    {
        this.Env.Database.Returns(UserLogSql.LatestName, Row(Stored()));

        await this.Update(Profile());
        await this.Update(Profile());

        this.DbCalls.ShouldBe([$"db {UserLogSql.LatestName}"]);
        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
        this.Tag(UserLogTelemetry.UserCache).ShouldBe(Some((object)"miss"));
    }

    [Fact]
    public async Task ANicknameChange_IsRecordedUnderTheLock_ThenLogged()
    {
        this.Known(Stored());
        this.Writes();

        await this.Update(Profile(displayName: "nick", hasNickname: true));

        this.Entries.Filter(entry =>
                entry is "begin" or "commit" || entry.StartsWith("db ", StringComparison.Ordinal)
            )
            .ShouldBe([
                "begin",
                $"db {UserLogSql.LockName}",
                $"db {UserLogSql.RecordName}",
                "commit",
            ]);
        this.Posted.ShouldBe([GuildLogType.NicknameUpdated]);
        this.Env.KnownProfiles.Peek(Guild, TheMember)
            .ShouldBe(Some(StoredProfile.Of(Profile(displayName: "nick", hasNickname: true))));
        this.Tag(UserLogTelemetry.UserChanges).ShouldBe(Some((object)"display_name"));
    }

    [Fact]
    public async Task AUsernameChange_SeenInTwoGuilds_IsLoggedInBoth_InEitherOrder()
    {
        var other = new GuildId(11);
        this.Known(Stored(), Guild);
        this.Known(Stored(), other);
        this.Writes();

        await this.Update(Profile("user2", guild: other));
        this.Env.Clock.Advance(TimeSpan.FromMinutes(5));
        await this.Update(Profile("user2"));

        this.Env.GuildLog.Sent.Map(message => (message.Guild, message.Type))
            .ShouldBe([
                (other, GuildLogType.UsernameUpdated),
                (Guild, GuildLogType.UsernameUpdated),
            ]);
    }

    [Fact]
    public async Task TheSameChangeTwice_IsLoggedOnce()
    {
        this.Known(Stored());
        this.Writes();

        await this.Update(Profile(avatar: "new"));
        await this.Update(Profile(avatar: "new"));

        this.Posted.ShouldBe([GuildLogType.AvatarUpdated]);
    }

    [Fact]
    public async Task AFailedWrite_LeavesTheCacheEntry_SoTheNextUpdateLogs()
    {
        this.Known(Stored());
        this.Env.Database.Affects(UserLogSql.LockName, 1)
            .Affects(UserLogSql.RecordName, 1)
            .Fails(UserLogSql.RecordName, new Unavailable("down"), 1);

        (await this.Attempt(LogProfileChange<GrimoireRuntime>.Run(Profile("user2"))))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
        this.Posted.ShouldBeEmpty();

        await this.Update(Profile("user2"));

        this.Posted.ShouldBe([GuildLogType.UsernameUpdated]);
    }

    [Fact]
    public async Task WithTheLogOff_TheChangeIsRecorded_ButNothingIsBuilt()
    {
        this.Known(Stored());
        this.Writes();
        this.Env.GuildLog.Logged = false;

        await this.Update(Profile(avatar: "new"));

        this.DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        this.Posted.ShouldBeEmpty();
        this.Entries.ShouldNotContain(entry =>
            entry.StartsWith("attachments", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ANewAvatar_IsDownloadedAndAttached()
    {
        this.Known(Stored());
        this.Writes();
        this.Env.Attachments.Answers(
            UserAvatar("new"),
            new AttachmentDownload.Downloaded("new.png", new byte[] { 1, 2, 3 })
        );

        await this.Update(Profile(avatar: "new"));

        var message = this.Env.GuildLog.Sent.Single().Message;
        message.Files.Count.ShouldBe(1);
        message.Embeds[0].Thumbnail!.Url!.ToString().ShouldBe(UserAvatar("abc"));
        (message.Embeds[0].Fields ?? []).ShouldNotContain(field => field.Name == "Attachments");
    }

    [Fact]
    public async Task AFirstValue_IsRecordedQuietly()
    {
        this.Env.Database.Returns(
            UserLogSql.LatestName,
            Row(Stored(displayName: new StoredDisplayName.LegacyNoNickname()))
        );
        this.Writes();

        await this.Update(Profile());

        this.DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        this.Posted.ShouldBeEmpty();
        this.Tag(UserLogTelemetry.UserSilent).ShouldBe(Some((object)"display_name"));
    }
}

public sealed class RecordJoinTests : UserLogEffectTestBase
{
    [Fact]
    public async Task ARejoinAfterAUsernameChange_StoresItQuietly_AndLogsTheJoin()
    {
        this.Env.Database.Returns(UserLogSql.LatestName, Row(Stored("old")));
        this.Writes();
        this.Env.Invites.Track(Guild, new InviteListing([], true), At).Run();
        this.Env.Discord.HasInvites(Guild, new InviteListing([], true));

        await this.Run(
            RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5))
        );

        this.DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        this.Posted.ShouldBe([GuildLogType.UserJoined]);
        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(StoredProfile.Of(Profile())));
        this.Tag(UserLogTelemetry.JoinInvite).ShouldBe(Some((object)"vanity"));
    }

    [Fact]
    public async Task WithTheJoinLogOff_HistoryIsStored_AndTheInvitesAreNotRead()
    {
        this.Env.Database.Returns(UserLogSql.LatestName, Row(Stored(null) with { Avatar = None }));
        this.Writes();
        this.Env.GuildLog.Logged = false;

        await this.Run(
            RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5))
        );

        this.DbCalls.ShouldContain($"db {UserLogSql.RecordName}");
        this.Entries.ShouldNotContain("discord Discord.GetInvites");
        this.Entries.ShouldNotContain("invites Listed");
    }

    [Fact]
    public async Task AJoinWithNothingNew_WritesNothing()
    {
        this.Env.Database.Returns(UserLogSql.LatestName, Row(Stored()));

        await this.Run(
            RecordJoin<GrimoireRuntime>.Run(new JoinedMember(Profile(), At.AddYears(-1), 5))
        );

        this.DbCalls.ShouldBe([$"db {UserLogSql.LatestName}"]);
    }
}

public sealed class LogLeaveTests : UserLogEffectTestBase
{
    [Fact]
    public async Task ALeave_ForgetsTheMember_AndIsLogged()
    {
        this.Known(Stored());

        await this.Run(
            LogLeave<GrimoireRuntime>.Run(
                new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, [], 4)
            )
        );

        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(None);
        this.Posted.ShouldBe([GuildLogType.UserLeft]);
        this.DbCalls.ShouldBeEmpty();
    }
}

public sealed class SyncProfilesTests : UserLogEffectTestBase
{
    private static readonly GuildId _second = new(11);

    private static UserLogSql.LatestOfRow OfRow(StoredProfile stored) =>
        new(
            TheMember,
            stored.Username,
            stored.DisplayName is not StoredDisplayName.Missing,
            stored.DisplayName is StoredDisplayName.Name(var name) ? Some(name) : None,
            stored.Avatar
        );

    [Fact]
    public async Task OneGuildFailing_StillSyncsTheNext()
    {
        this.Env.Database.Returns<UserLogSql.LatestOfRow>(UserLogSql.LatestOfName, _ =>
                [OfRow(Stored("old"))]
            )
            .Fails(UserLogSql.LatestOfName, new Unavailable("down"), 1)
            .Returns(UserLogSql.RecordManyName, new UserLogSql.RecordedCounts(1, 0, 0));

        await this.Run(
            SyncProfiles<GrimoireRuntime>.Run([
                new GuildMembers(Guild, [Profile()]),
                new GuildMembers(_second, [Profile(guild: _second)]),
            ])
        );

        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(None);
        this.Env.KnownProfiles.Peek(_second, TheMember).ShouldBe(Some(Stored()));
        this.Env.Log.Entries.ShouldContain(entry =>
            entry.Template.StartsWith("Could not sync", StringComparison.Ordinal)
        );
        this.Tag(UserLogTelemetry.SyncUsernames).ShouldBe(Some((object)1));
        this.Posted.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSummary_AddsUpEveryGuild()
    {
        this.Env.Database.Returns(UserLogSql.LatestOfName, OfRow(Stored("old")))
            .Returns(UserLogSql.RecordManyName, new UserLogSql.RecordedCounts(1, 2, 3));

        await this.Run(
            SyncProfiles<GrimoireRuntime>.Run([
                new GuildMembers(Guild, [Profile()]),
                new GuildMembers(_second, [Profile(guild: _second)]),
            ])
        );

        this.Tag(UserLogTelemetry.SyncMembers).ShouldBe(Some((object)2));
        this.Tag(UserLogTelemetry.SyncUsernames).ShouldBe(Some((object)2));
        this.Tag(UserLogTelemetry.SyncDisplayNames).ShouldBe(Some((object)4));
        this.Tag(UserLogTelemetry.SyncAvatars).ShouldBe(Some((object)6));
    }

    [Fact]
    public async Task NothingNew_WritesNothing_ButFillsTheCache()
    {
        this.Env.Database.Returns(UserLogSql.LatestOfName, OfRow(Stored()));

        await this.Run(SyncProfiles<GrimoireRuntime>.Run([new GuildMembers(Guild, [Profile()])]));

        this.DbCalls.ShouldBe([$"db {UserLogSql.LatestOfName}"]);
        this.Env.KnownProfiles.Peek(Guild, TheMember).ShouldBe(Some(Stored()));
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
