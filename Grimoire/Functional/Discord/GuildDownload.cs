// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Functional.Discord;

/// <summary>The shell: marks the guild download as finished.</summary>
[UsedImplicitly]
internal sealed class GuildDownloadHandler(GuildDownload download)
    : IEventHandler<GuildDownloadCompletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs args)
    {
        download.Complete();
        return Task.CompletedTask;
    }
}

/// <summary>Whether DSharpPlus has finished its startup guild download in this process. Set once, never cleared.</summary>
internal sealed class GuildDownload
{
    private readonly Atom<bool> _completed = Atom(false);

    public bool Completed => this._completed.Value;

    public void Complete() => this._completed.Swap(_ => true);
}
