// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     An attachment's full URL, signed by Discord, from which the file can be downloaded. Some stored rows hold only
///     the file name.
/// </summary>
public readonly record struct AttachmentUrl
{
    private AttachmentUrl(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps the value as given, without validating it.</summary>
    public static AttachmentUrl Create(string value) => new(value);

    public override string ToString() => Value;
}
