// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     Where a text command points: a channel the shell already holds, or an id the core looks up.
/// </summary>
public closed record TargetInput
{
    /// <summary>Slash's resolved channel, or the channel the command was run in.</summary>
    public sealed record Known(ChannelSnapshot Channel) : TargetInput;

    /// <summary>A text mention, link or id: not looked up yet.</summary>
    public sealed record ById(ChannelId Channel) : TargetInput;

    /// <summary>This case as a <see cref="TargetInput" />.</summary>
    public TargetInput As() => this;
}
