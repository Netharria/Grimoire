// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>Answers each URL from what the test set: downloaded bytes, or a failure. Other URLs aren't images.</summary>
public sealed class FakeAttachments(Journal journal) : IAttachmentIO
{
    private readonly Atom<HashMap<string, AttachmentDownload>> _answers = Atom(
        HashMap<string, AttachmentDownload>()
    );

    public IO<Seq<AttachmentDownload>> Download(Seq<string> urls) =>
        IO.lift(() =>
        {
            journal.Add($"attachments Download {urls.Count}");
            return urls.Map(url =>
                this._answers.Value.Find(url)
                    .IfNone(() =>
                        new AttachmentDownload.NotAnImage(
                            Path.GetFileName(new Uri(url).AbsolutePath)
                        )
                    )
            );
        });

    public FakeAttachments Answers(string url, AttachmentDownload download)
    {
        this._answers.Swap(answers => answers.AddOrUpdate(url, download));
        return this;
    }
}
