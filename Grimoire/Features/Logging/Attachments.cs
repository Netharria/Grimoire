// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Logging;

/// <summary>A stored attachment, fetched for a log: not an image, downloaded, or failed.</summary>
public closed record AttachmentDownload
{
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

    /// <summary>This case as a <see cref="AttachmentDownload" />.</summary>
    public AttachmentDownload As() => this;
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

public static class Attachments<RT>
    where RT : Has<Eff<RT>, IAttachmentIO>
{
    public static Eff<RT, Seq<AttachmentDownload>> Download(Seq<string> urls) =>
        urls.IsEmpty
            ? Eff<RT, Seq<AttachmentDownload>>.Pure([])
            : Has<Eff<RT>, RT, IAttachmentIO>.ask.As().Bind(io => io.Download(urls).As());
}

public sealed partial class LiveAttachmentIO : IAttachmentIO
{
    /// <summary>Discord's upload limit for a server without boosts.</summary>
    internal const long MaxFileSize = 10 * 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly IReadOnlyList<string> _imageExtensions;
    private readonly ILogger<LiveAttachmentIO> _logger;

    public LiveAttachmentIO(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<LiveAttachmentIO> logger
    )
    {
        this._httpClient = httpClientFactory.CreateClient("Default");
        var extensions = configuration.GetValue<string>("validImageExtensions");
        if (string.IsNullOrWhiteSpace(extensions))
            throw new ArgumentException("Did not find the configuration for valid extensions");
        this._imageExtensions = [.. extensions.Split(',')];
        this._logger = logger;
    }

    public IO<Seq<AttachmentDownload>> Download(Seq<string> urls) =>
        IO.liftAsync(async env =>
            toSeq(
                await Task.WhenAll(
                    urls.Filter(url => !string.IsNullOrWhiteSpace(url))
                        .Map(AttachmentRef.Parse)
                        .Map(file => this.Fetch(file, env.Token))
                )
            )
        );

    private Task<AttachmentDownload> Fetch(AttachmentRef file, CancellationToken token) =>
        this._imageExtensions.Contains(
            Path.GetExtension(file.Name),
            StringComparer.OrdinalIgnoreCase
        )
            ? this.DownloadImage(file, token)
            : Task.FromResult(new AttachmentDownload.NotAnImage(file.Name).As());

    /// <summary>
    ///     The whole image, read into memory now, while its signed URL is fresh. A file over <see cref="MaxFileSize" />
    ///     counts as failed; the read stops one buffer past the limit.
    /// </summary>
    private async Task<AttachmentDownload> DownloadImage(
        AttachmentRef file,
        CancellationToken token
    )
    {
        if (file.Uri is not { } uri)
        {
            if (file.RefusedHost is { } host)
                LogHostRefused(this._logger, host, file.Name);
            return new AttachmentDownload.Failed(file.Name);
        }

        try
        {
            using var response = await this._httpClient.GetAsync(
                uri,
                HttpCompletionOption.ResponseHeadersRead,
                token
            );
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxFileSize)
                return new AttachmentDownload.Failed(file.Name);

            await using var body = await response.Content.ReadAsStreamAsync(token);
            using var content = new MemoryStream(
                InitialCapacity(response.Content.Headers.ContentLength)
            );
            var buffer = new byte[81920];
            int read;
            while (
                content.Length <= MaxFileSize && (read = await body.ReadAsync(buffer, token)) > 0
            )
                content.Write(buffer, 0, read);
            return content.Length > MaxFileSize
                ? new AttachmentDownload.Failed(file.Name)
                : new AttachmentDownload.Downloaded(
                    file.Name,
                    content.GetBuffer().AsMemory(0, (int)content.Length)
                );
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            LogDownloadFailed(this._logger, ex, uri.Host, file.Name);
            return new AttachmentDownload.Failed(file.Name);
        }
    }

    /// <summary>The download buffer's starting size: the announced length, else empty.</summary>
    private static int InitialCapacity(long? contentLength) =>
        contentLength is { } length and > 0 and <= MaxFileSize ? (int)length : 0;

    [LoggerMessage(
        LogLevel.Debug,
        "Did not download the image {FileName}: {Host} isn't a Discord host"
    )]
    static partial void LogHostRefused(ILogger logger, string host, string fileName);

    [LoggerMessage(LogLevel.Warning, "Could not download the image {FileName} from {Host}")]
    static partial void LogDownloadFailed(
        ILogger logger,
        Exception ex,
        string host,
        string fileName
    );
}

/// <summary>
///     A stored attachment's name and where to fetch it: an https URL on one of <see cref="DiscordHosts" />, or none.
///     <see cref="RefusedHost" /> is the host of an absolute URL that isn't one of them.
/// </summary>
internal sealed record AttachmentRef(string Name, Uri? Uri, string? RefusedHost = null)
{
    /// <summary>The hosts Discord serves attachments from.</summary>
    public static readonly FrozenSet<string> DiscordHosts = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "cdn.discordapp.com",
        "media.discordapp.net"
    );

    /// <summary>Parses a stored attachment. The name comes from the URL's path, without its query string.</summary>
    public static AttachmentRef Parse(string stored) =>
        Uri.TryCreate(stored, UriKind.Absolute, out var uri)
            ? Of(Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)), uri)
            : new AttachmentRef(stored, null);

    private static AttachmentRef Of(string name, Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && DiscordHosts.Contains(uri.Host)
            ? new AttachmentRef(name, uri)
            : new AttachmentRef(name, null, uri.Host);
}
