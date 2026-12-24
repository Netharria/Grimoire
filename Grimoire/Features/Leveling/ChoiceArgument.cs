// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Leveling;

/// <summary>Reads a slash choice as DSharpPlus hands it to a converter. Pure.</summary>
public static class ChoiceArgument
{
    /// <summary>The choice as an <typeparamref name="T" />, when the argument is a whole number that names one.</summary>
    [Pure]
    public static T? Of<T>(object? argument)
        where T : struct, Enum =>
        argument switch
        {
            int value => Named<T>(value),
            long value when value is >= int.MinValue and <= int.MaxValue => Named<T>((int)value),
            _ => null,
        };

    [Pure]
    private static T? Named<T>(int value)
        where T : struct, Enum =>
        Enum.IsDefined(typeof(T), value) ? (T)Enum.ToObject(typeof(T), value) : null;
}
