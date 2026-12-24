// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Grimoire.IntegrationTests.FakeDiscord;

/// <summary>
///     Replaces the bot's "Default" HttpClient, which downloads avatars and attachments to re-upload them in logs. It
///     answers every GET with a tiny PNG and records the URL, so tests never reach the real network.
/// </summary>
public sealed class FakeCdn : HttpMessageHandler
{
    private static readonly byte[] _onePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="
    );

    private readonly ConcurrentDictionary<string, long> _claimedSizes = new();

    private readonly ConcurrentQueue<Uri> _downloads = new();

    public IReadOnlyCollection<Uri> Downloads => this._downloads;

    /// <summary>Files whose name ends with <paramref name="fileName" /> claim to be <paramref name="size" /> bytes.</summary>
    public void ClaimSize(string fileName, long size) => this._claimedSizes[fileName] = size;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        this._downloads.Enqueue(request.RequestUri!);
        var content = new ByteArrayContent(_onePixelPng);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        foreach (var (fileName, size) in this._claimedSizes)
            if (request.RequestUri!.AbsolutePath.EndsWith(fileName, StringComparison.Ordinal))
                content.Headers.ContentLength = size;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }
}
