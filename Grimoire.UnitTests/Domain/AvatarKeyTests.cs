// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

public sealed class AvatarKeyTests
{
    private const string Cdn = "https://cdn.discordapp.com";

    private static Option<AvatarKey> Of(string url) => AvatarKey.Of(AvatarUrl.FromDiscord(url));

    [Theory]
    [InlineData(Cdn + "/avatars/123/abc.png?size=128")]
    [InlineData(Cdn + "/avatars/123/abc.png?size=1024")]
    [InlineData(Cdn + "/avatars/123/abc.webp")]
    public void AUserAvatar_IsItsHash_WhateverTheSizeOrFormat(string url) =>
        Of(url).ShouldBe(Some<AvatarKey>(new AvatarKey.User("abc")));

    [Theory]
    [InlineData(Cdn + "/avatars/123/a_abc.gif?size=128")]
    [InlineData(Cdn + "/avatars/123/a_abc.gif?size=1024")]
    public void AnAnimatedAvatar_KeepsItsPrefix(string url) =>
        Of(url).ShouldBe(Some<AvatarKey>(new AvatarKey.User("a_abc")));

    [Theory]
    [InlineData(Cdn + "/guilds/10/users/123/avatars/def.png?size=128")]
    [InlineData(Cdn + "/guilds/10/users/123/avatars/def.png?size=1024")]
    [InlineData(Cdn + "/guilds/10/users/123/avatars/def.gif?size=128")]
    public void AServerAvatar_IsAGuildKey(string url) =>
        Of(url).ShouldBe(Some<AvatarKey>(new AvatarKey.Guild("def")));

    [Theory]
    [InlineData(Cdn + "/embed/avatars/3.png")]
    [InlineData(Cdn + "/embed/avatars/3.png?size=128")]
    [InlineData(Cdn + "/embed/avatars/3.png?size=1024")]
    public void ADefaultAvatar_IsItsNumber(string url) =>
        Of(url).ShouldBe(Some<AvatarKey>(new AvatarKey.Default(3)));

    [Fact]
    public void AUserAndAServerAvatarWithTheSameHash_Differ() =>
        Of(Cdn + "/avatars/123/abc.png")
            .ShouldNotBe(Of(Cdn + "/guilds/10/users/123/avatars/abc.png"));

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://example.com/picture.png")]
    [InlineData(Cdn + "/embed/avatars/x.png")]
    [InlineData(Cdn + "/avatars/123/.png")]
    public void AnythingElse_HasNoKey(string url) => Of(url).ShouldBe(None);

    [Theory]
    [InlineData(16)]
    [InlineData(128)]
    [InlineData(512)]
    [InlineData(4096)]
    public void TheSizeQuery_NeverChangesTheKey(int size) =>
        Of($"{Cdn}/avatars/123/abc.png?size={size}").ShouldBe(Of($"{Cdn}/avatars/123/abc.png"));
}
