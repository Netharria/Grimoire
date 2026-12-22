// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Attachments;

/// <summary>A stored attachment, fetched for a log: not an image, downloaded, or failed.</summary>
public abstract record AttachmentDownload
{
    private AttachmentDownload()
    {
    }

    /// <summary>The file's name, from its URL's path.</summary>
    public abstract string Name { get; }

    /// <summary>A file the configured image extensions don't cover. Listed by name, never downloaded.</summary>
    public sealed record NotAnImage(string Name) : AttachmentDownload
    {
        public override string Name { get; } = Name;
    }

    /// <summary>An image, downloaded whole.</summary>
    public sealed record Downloaded(string Name, ReadOnlyMemory<byte> Bytes) : AttachmentDownload
    {
        public override string Name { get; } = Name;
    }

    /// <summary>An image that couldn't be downloaded, was too large, or was stored without a URL.</summary>
    public sealed record Failed(string Name) : AttachmentDownload
    {
        public override string Name { get; } = Name;
    }
}

/// <summary>Downloads stored attachments for the logs that re-upload them.</summary>
public interface IAttachmentIO
{
    /// <summary>
    ///     Every URL at once, in order. Never fails: a failed download is logged by host and file name, and is
    ///     <see cref="AttachmentDownload.Failed" />.
    /// </summary>
    IO<Seq<AttachmentDownload>> Download(Seq<string> urls);
}

public static class Attachments<RT> where RT : Has<Eff<RT>, IAttachmentIO>
{
    public static Eff<RT, Seq<AttachmentDownload>> Download(Seq<string> urls) =>
        urls.IsEmpty
            ? Eff<RT, Seq<AttachmentDownload>>.Pure([])
            : Has<Eff<RT>, RT, IAttachmentIO>.ask.As().Bind(io => io.Download(urls).As());
}

/// <summary>A stored attachment's name and where to fetch it.</summary>
internal sealed record AttachmentRef(string Name, Uri? Uri)
{
    /// <summary>Parses a stored attachment. The name comes from the URL's path, without its query string.</summary>
    public static AttachmentRef Parse(string stored)
        => Uri.TryCreate(stored, UriKind.Absolute, out var uri)
            ? new AttachmentRef(Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)), uri)
            : new AttachmentRef(stored, null);
}

public sealed partial class LiveAttachmentIO : IAttachmentIO
{
    /// <summary>Discord's upload limit for a server without boosts.</summary>
    internal const long MaxFileSize = 10 * 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly IReadOnlyList<string> _imageExtensions;
    private readonly ILogger<LiveAttachmentIO> _logger;

    public LiveAttachmentIO(IHttpClientFactory httpClientFactory, IConfiguration configuration,
        ILogger<LiveAttachmentIO> logger)
    {
        this._httpClient = httpClientFactory.CreateClient("Default");
        var extensions = configuration.GetValue<string>("validImageExtensions");
        if (string.IsNullOrWhiteSpace(extensions))
            throw new ArgumentException("Did not find the configuration for valid extensions");
        this._imageExtensions = [.. extensions.Split(',')];
        this._logger = logger;
    }

    public IO<Seq<AttachmentDownload>> Download(Seq<string> urls) =>
        IO.liftAsync(async env => toSeq(await Task.WhenAll(urls
            .Filter(url => !string.IsNullOrWhiteSpace(url))
            .Map(AttachmentRef.Parse)
            .Map(file => Fetch(file, env.Token)))));

    private Task<AttachmentDownload> Fetch(AttachmentRef file, CancellationToken token) =>
        this._imageExtensions.Contains(Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase)
            ? DownloadImage(file, token)
            : Task.FromResult<AttachmentDownload>(new AttachmentDownload.NotAnImage(file.Name));

    /// <summary>
    ///     The whole image, read into memory now, while its signed URL is fresh. A file over <see cref="MaxFileSize" />
    ///     counts as failed; the read stops one buffer past the limit.
    /// </summary>
    private async Task<AttachmentDownload> DownloadImage(AttachmentRef file, CancellationToken token)
    {
        if (file.Uri is not { } uri)
            return new AttachmentDownload.Failed(file.Name);
        try
        {
            using var response = await this._httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxFileSize)
                return new AttachmentDownload.Failed(file.Name);

            await using var body = await response.Content.ReadAsStreamAsync(token);
            using var content = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while (content.Length <= MaxFileSize && (read = await body.ReadAsync(buffer, token)) > 0)
                content.Write(buffer, 0, read);
            return content.Length > MaxFileSize
                ? new AttachmentDownload.Failed(file.Name)
                : new AttachmentDownload.Downloaded(file.Name, content.ToArray());
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            LogDownloadFailed(this._logger, ex, uri.Host, file.Name);
            return new AttachmentDownload.Failed(file.Name);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Could not download the image {FileName} from {Host}")]
    static partial void LogDownloadFailed(ILogger logger, Exception ex, string host, string fileName);
}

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
    public static DiscordMessageBuilder Build(DiscordEmbedBuilder lead, UserId author, Seq<AttachmentDownload> files,
        bool listImages = true)
    {
        var images = files.Filter(file => file is not AttachmentDownload.NotAnImage);
        var embed = new DiscordEmbedBuilder(lead);
        if (listImages && !images.IsEmpty)
            embed.AddMessageTextToFields("Attachments", NameList(images));
        if (files.Filter(file => file is AttachmentDownload.NotAnImage) is { IsEmpty: false } others)
            embed.AddMessageTextToFields("Non-Image Attachments", NameList(others));
        if (files.Filter(file => file is AttachmentDownload.Failed) is { IsEmpty: false } failed)
            embed.AddMessageTextToFields("Failed to download these images.", NameList(failed));

        var downloaded = files.Choose(file => file is AttachmentDownload.Downloaded image ? Some(image) : None);
        var message = new DiscordMessageBuilder();
        if (downloaded.IsEmpty)
            return message.AddEmbed(embed);

        foreach (var (image, index) in downloaded.Select((image, index) => (image, index)))
        {
            var fileName = $"attachment{index}{Path.GetExtension(image.Name).ToLowerInvariant()}";
            message.AddEmbed((index == 0 ? embed : new DiscordEmbedBuilder())
                .WithUrl($"https://discord.com/users/{author}/{GallerySize * (index / GallerySize)}")
                .WithImageUrl($"attachment://{fileName}"));
            message.AddFile(fileName, new MemoryStream(image.Bytes.ToArray(), false), AddFileOptions.ResetStream);
        }

        return message;
    }

    /// <summary>At most how many characters <see cref="Build" /> adds to the lead embed for these files.</summary>
    [Pure]
    public static int ListedLength(Seq<AttachmentDownload> files) =>
        files.IsEmpty ? 0 : 80 + files.Sum(file => file.Name.Length + 5);

    private static string NameList(Seq<AttachmentDownload> files) =>
        string.Join("\n", files.Map(file => $"**{file.Name}**"));
}
