// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Logging;

namespace Grimoire.UnitTests.Features.Logging;

public sealed class AttachmentEmbedsTests
{
    private static readonly UserId _author = new(40);

    private static DiscordEmbedBuilder Lead() =>
        new DiscordEmbedBuilder().WithDescription("the text");

    private static AttachmentDownload Image(string name) =>
        new AttachmentDownload.Downloaded(name, new byte[] { 1 });

    [Fact]
    public void WithoutFiles_TheLeadIsTheOnlyEmbed()
    {
        var message = AttachmentEmbeds.Build(Lead(), _author, []);

        message.Embeds.ShouldHaveSingleItem().Description.ShouldBe("the text");
        message.Files.ShouldBeEmpty();
    }

    [Fact]
    public void FourImages_AreOneGallery_TheFirstInTheLead()
    {
        var message = AttachmentEmbeds.Build(
            Lead(),
            _author,
            [Image("a.png"), Image("b.PNG"), Image("c.jpg"), Image("d.gif")]
        );

        message.Embeds.Count.ShouldBe(4);
        message.Embeds[0].Description.ShouldBe("the text");
        message
            .Embeds.Select(embed => embed.Url)
            .Distinct()
            .ShouldHaveSingleItem()!
            .ToString()
            .ShouldBe("https://discord.com/users/40/0");
        message
            .Files.Select(file => file.FileName)
            .ShouldBe(["attachment0.png", "attachment1.png", "attachment2.jpg", "attachment3.gif"]);
    }

    [Fact]
    public void OnlyTheLead_CarriesTheText_AndEachEmbedShowsItsOwnFile()
    {
        var message = AttachmentEmbeds.Build(Lead(), _author, [Image("a.png"), Image("b.png")]);

        message.Embeds[1].Description.ShouldBeNull();
        message
            .Embeds.Select(embed => embed.Image!.Url!.ToString())
            .ShouldBe(["attachment://attachment0.png", "attachment://attachment1.png"]);
    }

    [Fact]
    public void AFifthImage_StartsASecondGallery() =>
        AttachmentEmbeds
            .Build(
                Lead(),
                _author,
                [.. Enumerable.Range(0, 5).Select(index => Image($"{index}.png"))]
            )
            .Embeds[4]
            .Url!.ToString()
            .ShouldBe("https://discord.com/users/40/4");

    [Fact]
    public void TheFiles_AreListedByKind()
    {
        var message = AttachmentEmbeds.Build(
            Lead(),
            _author,
            [
                Image("cat.png"),
                new AttachmentDownload.NotAnImage("notes.txt"),
                new AttachmentDownload.Failed("gone.png"),
            ]
        );

        message
            .Embeds[0]
            .Fields!.Select(field => (field.Name, field.Value))
            .ShouldBe([
                ("Attachments", "**cat.png**\n**gone.png**"),
                ("Non-Image Attachments", "**notes.txt**"),
                ("Failed to download these images.", "**gone.png**"),
            ]);
    }

    [Fact]
    public void WithoutListingImages_OnlyOtherFilesAreListed() =>
        AttachmentEmbeds
            .Build(Lead(), _author, [Image("cat.png")], false)
            .Embeds[0]
            .Fields.ShouldBeEmpty();
}
