// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Runtime.InteropServices;
using LanguageExt;

namespace Grimoire.Features.Logging;

/// <summary>How a log shows its attachments. Pure.</summary>
public static class AttachmentEmbeds
{
    /// <summary>Images per gallery: Discord groups embeds that share a URL, up to four.</summary>
    private const int GallerySize = 4;

    /// <summary>
    ///     The lead embed lists the files (with <paramref name="listImages" />), the other files and the failed ones.
    ///     Each downloaded image is attached and shown, the first in the lead embed, grouped four to a gallery.
    /// </summary>
    [Pure]
    public static DiscordMessageBuilder Build(
        DiscordEmbedBuilder lead,
        UserId author,
        Seq<AttachmentDownload> files,
        bool listImages = true
    )
    {
        var images = files.Filter(file => file is not AttachmentDownload.NotAnImage);
        var embed = new DiscordEmbedBuilder(lead);
        if (listImages && !images.IsEmpty)
            embed.AddMessageTextToFields("Attachments", NameList(images));
        if (
            files.Filter(file => file is AttachmentDownload.NotAnImage) is { IsEmpty: false } others
        )
            embed.AddMessageTextToFields("Non-Image Attachments", NameList(others));
        if (files.Filter(file => file is AttachmentDownload.Failed) is { IsEmpty: false } failed)
            embed.AddMessageTextToFields("Failed to download these images.", NameList(failed));

        var downloaded = files.Choose(file =>
            file is AttachmentDownload.Downloaded image ? Some(image) : None
        );
        var message = new DiscordMessageBuilder();
        if (downloaded.IsEmpty)
            return message.AddEmbed(embed);

        foreach (var (image, index) in downloaded.Select((image, index) => (image, index)))
        {
            var fileName = $"attachment{index}{Path.GetExtension(image.Name).ToLowerInvariant()}";
            message.AddEmbed(
                (index == 0 ? embed : new DiscordEmbedBuilder())
                    .WithUrl(
                        $"https://discord.com/users/{author}/{GallerySize * (index / GallerySize)}"
                    )
                    .WithImageUrl($"attachment://{fileName}")
            );
            message.AddFile(fileName, ReadOnlyStream(image.Bytes), AddFileOptions.ResetStream);
        }

        return message;
    }

    /// <summary>A read-only stream over the bytes, sharing their array when they have one.</summary>
    private static MemoryStream ReadOnlyStream(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetArray(bytes, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, false)
            : new MemoryStream(bytes.ToArray(), false);

    private static string NameList(Seq<AttachmentDownload> files) =>
        string.Join("\n", files.Map(file => $"**{file.Name}**"));
}
