// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using System.Net;
using Grimoire.Features.Logging;
using Grimoire.Functional.Effects;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Grimoire.UnitTests.Features.Logging;

/// <summary>The live download over a handler that answers every request with a few bytes.</summary>
public sealed class LiveAttachmentIOTests : IDisposable
{
    private readonly HttpClient _client = new(new Bytes());

    public void Dispose() => this._client.Dispose();

    private LiveAttachmentIO Io(string? extensions)
    {
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient("Default").Returns(this._client);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([KeyValuePair.Create("validImageExtensions", extensions)])
            .Build();
        return new LiveAttachmentIO(clients, configuration, NullLogger<LiveAttachmentIO>.Instance);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Without_configured_extensions_it_cannot_start(string? extensions) =>
        Should
            .Throw<ArgumentException>(() => this.Io(extensions))
            .Message.ShouldBe("Did not find the configuration for valid extensions");

    [Fact]
    public async Task Images_are_downloaded_other_files_listed_and_blank_urls_dropped()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        var downloads = await this.Io(".png,.jpg")
            .Download([
                "",
                " ",
                "https://cdn.discordapp.com/attachments/1/2/cat.png",
                "https://cdn.discordapp.com/attachments/1/2/notes.pdf",
                "https://media.discordapp.net/attachments/1/2/dog.JPG",
            ])
            .RunAsync(linked.Env);

        downloads
            .Map(download => (download.GetType().Name, download.Name))
            .ShouldBe([
                (nameof(AttachmentDownload.Downloaded), "cat.png"),
                (nameof(AttachmentDownload.NotAnImage), "notes.pdf"),
                (nameof(AttachmentDownload.Downloaded), "dog.JPG"),
            ]);
        downloads
            .Head.ShouldBeSome()
            .ShouldBeOfType<AttachmentDownload.Downloaded>()
            .Bytes.ToArray()
            .ShouldBe(Bytes.Body);
    }

    private sealed class Bytes : HttpMessageHandler
    {
        public static readonly byte[] Body = [1, 2, 3];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) }
            );
    }
}
