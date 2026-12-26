// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging;

namespace Grimoire.UnitTests.Features.Logging;

public sealed class AttachmentRefTests
{
    [Theory]
    [InlineData("https://cdn.discordapp.com/attachments/1/2/cat.png?ex=1")]
    [InlineData("https://media.discordapp.net/attachments/1/2/cat.png")]
    [InlineData("https://CDN.DiscordApp.com/attachments/1/2/cat.png")]
    public void AnHttpsUrl_OnADiscordHost_IsFetched(string stored)
    {
        var file = AttachmentRef.Parse(stored);

        (file.Name, file.Uri?.AbsoluteUri, file.RefusedHost).ShouldBe(
            ("cat.png", new Uri(stored).AbsoluteUri, null)
        );
    }

    [Theory]
    [InlineData("http://cdn.discordapp.com/attachments/1/2/cat.png", "cdn.discordapp.com")]
    [InlineData("https://example.com/cat.png", "example.com")]
    [InlineData("http://169.254.169.254/latest/meta-data/cat.png", "169.254.169.254")]
    public void AnyOtherUrl_IsNotFetched_AndNamesItsHost(string stored, string host)
    {
        var file = AttachmentRef.Parse(stored);

        (file.Name, file.Uri, file.RefusedHost).ShouldBe(("cat.png", null, host));
    }

    [Fact]
    public void AStoredFileName_IsNotFetched() =>
        AttachmentRef.Parse("cat.png").ShouldBe(new AttachmentRef("cat.png", null));
}
