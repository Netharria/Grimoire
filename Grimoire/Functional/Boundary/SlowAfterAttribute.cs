// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Trees;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The command counts as slow only past <paramref name="seconds" />, in place of
///     <see cref="CommandBoundary.SlowCommandMs" />.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SlowAfterAttribute(int seconds) : Attribute
{
    /// <summary>The limit in milliseconds.</summary>
    public long Milliseconds => seconds * 1000L;

    /// <summary>The slow limit of <paramref name="command" />: its attribute's, or the default.</summary>
    public static long Of(Command command) =>
        command.Attributes.OfType<SlowAfterAttribute>().FirstOrDefault()?.Milliseconds
        ?? CommandBoundary.SlowCommandMs;
}
