// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
namespace Grimoire.UnitTests.Domain;

public sealed class AttachmentUrlTests
{
    [Fact]
    public void Discord_s_value_is_kept_as_it_is()
    {
        var url = AttachmentUrl.FromDiscord(
            "https://cdn.discordapp.com/attachments/1/2/cat.png?ex=1"
        );

        url.Value.ShouldBe("https://cdn.discordapp.com/attachments/1/2/cat.png?ex=1");
        url.ToString().ShouldBe(url.Value);
    }
}
