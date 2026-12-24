// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Commands;

public static class ChannelLine<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Off without a lookup; otherwise the channel, cache first, with NotFound as deleted.</summary>
    public static Eff<RT, ChannelLine> Of(ChannelId? channel) =>
        channel is { } id
            ? Effect
                .OrNone(Discord<RT>.GetChannel(id))
                .Map(found =>
                    found.Match(
                        _ => new ChannelLine.Found(id).As(),
                        () => new ChannelLine.Deleted(id).As()
                    )
                )
            : Eff<RT, ChannelLine>.Pure(new ChannelLine.Off());
}

/// <summary>How a settings View shows a channel setting: off, the channel, or a channel Discord no longer has.</summary>
public closed record ChannelLine
{
    /// <summary>"Off", the mention, or "deleted channel (`id`)".</summary>
    [Pure]
    public static string Text(ChannelLine line) =>
        line switch
        {
            Found found => MentionText.Of(found.Channel),
            Deleted deleted => $"deleted channel (`{deleted.Channel.Value}`)",
            Off => "Off",
        };

    public sealed record Off : ChannelLine;

    public sealed record Found(ChannelId Channel) : ChannelLine;

    public sealed record Deleted(ChannelId Channel) : ChannelLine;

    /// <summary>This case as a <see cref="ChannelLine" />.</summary>
    public ChannelLine As() => this;
}
