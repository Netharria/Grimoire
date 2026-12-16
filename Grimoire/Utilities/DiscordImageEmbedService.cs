// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Attachments;

namespace Grimoire.Utilities;

public interface IDiscordImageEmbedService
{
    Task<DiscordMessageBuilder> BuildImageEmbedAsync(string[] urls, UserId userId, DiscordEmbed embed,
        bool displayFileNames = true);
}

/// <summary>Downloads through <see cref="IAttachmentIO" /> and builds with <see cref="AttachmentEmbeds" />.</summary>
public sealed class DiscordImageEmbedService(IAttachmentIO attachments) : IDiscordImageEmbedService
{
    public async Task<DiscordMessageBuilder> BuildImageEmbedAsync(string[] urls, UserId userId, DiscordEmbed embed,
        bool displayFileNames = true)
    {
        var files = await attachments.Download(toSeq(urls)).RunAsync();
        return AttachmentEmbeds.Build(new DiscordEmbedBuilder(embed), userId, files, displayFileNames);
    }
}
