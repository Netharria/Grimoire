// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>A custom command as its newest version has it.</summary>
/// <param name="Author">Who saved this version: <c>System</c> for a version that recorded no moderator.</param>
public sealed record LearnedCommand(
    CustomCommandName Name,
    CommandFormat Format,
    CustomCommandContent Content,
    CommandAccess Access,
    ModerationActor Author,
    DateTimeOffset CreatedAt
);

/// <summary>How a custom command is posted.</summary>
public closed record CommandFormat
{
    public static CommandFormat PlainText { get; } = new Plain();

    /// <summary>As the text of a message.</summary>
    public sealed record Plain : CommandFormat;

    /// <summary>As the description of one embed, in its colour or Discord's default.</summary>
    public sealed record Embed(Option<CustomCommandEmbedColor> Colour) : CommandFormat;

    /// <summary>This case as a <see cref="CommandFormat" />.</summary>
    public CommandFormat As() => this;
}
