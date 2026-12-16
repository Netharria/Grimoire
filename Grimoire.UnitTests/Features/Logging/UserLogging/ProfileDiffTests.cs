// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.UserLogging.UserLogFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

public sealed class ProfileDiffTests
{
    private static Seq<ProfileChange> Update(StoredProfile stored, MemberProfile now) =>
        ProfileDiff.Of(stored, now, DiffMode.Update);

    private static Seq<ProfileChange> Sync(StoredProfile stored, MemberProfile now) =>
        ProfileDiff.Of(stored, now, DiffMode.Sync);

    [Fact]
    public void NothingChanged_IsNoChange() => Update(Stored(), Profile()).ShouldBeEmpty();

    [Fact]
    public void ARoleChange_ChangesNothing_EvenWithMainsSmallerAvatarUrl() =>
        Update(Stored(avatarUrl: "https://cdn.discordapp.com/avatars/40/abc.png?size=128"), Profile()).ShouldBeEmpty();

    [Fact]
    public void ANewUsername_IsLogged() =>
        Update(Stored(), Profile(username: "user2", displayName: "user2")).ShouldBe([
            new ProfileChange.UsernameChanged(Username.Create("user1"), Username.Create("user2")),
            new ProfileChange.DisplayNameChanged(DisplayName.FromDiscord("user1"), DisplayName.FromDiscord("user2"))
        ]);

    [Fact]
    public void ACaseOnlyChange_Counts() =>
        Update(Stored(displayName: Name("bob")), Profile(displayName: "Bob", hasNickname: true)).ShouldBe([
            new ProfileChange.DisplayNameChanged(DisplayName.FromDiscord("bob"), DisplayName.FromDiscord("Bob"))
        ]);

    [Fact]
    public void AGlobalNameChange_WithoutANickname_IsADisplayNameChange() =>
        Update(Stored(displayName: Name("Old Global")), Profile(displayName: "New Global")).ShouldBe([
            new ProfileChange.DisplayNameChanged(DisplayName.FromDiscord("Old Global"),
                DisplayName.FromDiscord("New Global"))
        ]);

    [Fact]
    public void ANewAvatar_IsLogged() =>
        Update(Stored(), Profile(avatar: "new")).ShouldBe([
            new ProfileChange.AvatarChanged(AvatarFileName.Create(UserAvatar("abc")),
                AvatarFileName.Create(UserAvatar("new")))
        ]);

    [Fact]
    public void LeavingAServerAvatar_IsLogged()
    {
        var serverAvatar = "https://cdn.discordapp.com/guilds/10/users/40/avatars/abc.png?size=1024";

        Update(Stored(avatarUrl: serverAvatar), Profile()).Single().ShouldBeOfType<ProfileChange.AvatarChanged>();
    }

    [Fact]
    public void NoStoredRows_AreRecordedQuietly() =>
        Update(Stored(username: null, displayName: new StoredDisplayName.Missing(), avatarUrl: null) with
            {
                Avatar = None
            }, Profile())
            .ShouldBe([
                new ProfileChange.Silent(ProfileField.Username), new ProfileChange.Silent(ProfileField.DisplayName),
                new ProfileChange.Silent(ProfileField.Avatar)
            ]);

    [Fact]
    public void ALegacyNoNicknameRow_WithoutANicknameNow_IsBroughtUpToDateQuietly() =>
        Update(Stored(displayName: new StoredDisplayName.LegacyNoNickname()), Profile())
            .ShouldBe([new ProfileChange.Silent(ProfileField.DisplayName)]);

    [Fact]
    public void ALegacyNoNicknameRow_WithANicknameNow_IsLoggedFromNone() =>
        Update(Stored(displayName: new StoredDisplayName.LegacyNoNickname()),
                Profile(displayName: "nick", hasNickname: true))
            .ShouldBe([new ProfileChange.DisplayNameChanged(None, DisplayName.FromDiscord("nick"))]);

    [Fact]
    public void AStoredAvatarWithNoKey_IsReplacedQuietly() =>
        Update(Stored(avatarUrl: "https://example.com/old.png"), Profile())
            .ShouldBe([new ProfileChange.Silent(ProfileField.Avatar)]);

    [Fact]
    public void Sync_RecordsEveryChangeQuietly() =>
        Sync(Stored(displayName: new StoredDisplayName.LegacyNoNickname()),
                Profile(username: "user2", displayName: "nick", hasNickname: true, avatar: "new"))
            .ShouldBe([
                new ProfileChange.Silent(ProfileField.Username), new ProfileChange.Silent(ProfileField.DisplayName),
                new ProfileChange.Silent(ProfileField.Avatar)
            ]);

    [Fact]
    public void Sync_OfNothingChanged_IsNoChange() => Sync(Stored(), Profile()).ShouldBeEmpty();

    [Theory]
    [InlineData("https://cdn.discordapp.com/avatars/40/abc.png?size=128", true)]
    [InlineData("https://cdn.discordapp.com/avatars/40/abc.gif?size=1024", true)]
    [InlineData("https://cdn.discordapp.com/avatars/40/other.png?size=1024", false)]
    [InlineData("https://example.com/abc.png", false)]
    public void SameAvatar_ComparesKeys(string stored, bool same) =>
        ProfileDiff.SameAvatar(AvatarFileName.Create(stored), AvatarFileName.Create(UserAvatar("abc"))).ShouldBe(same);

    [Fact]
    public void SameAvatar_WithoutKeys_ComparesText() =>
        ProfileDiff.SameAvatar(AvatarFileName.Create("x"), AvatarFileName.Create("x")).ShouldBeTrue();

    [Fact]
    public void StoredProfileOf_HoldsTheMembersValues() =>
        StoredProfile.Of(Profile()).ShouldBe(Stored());
}
