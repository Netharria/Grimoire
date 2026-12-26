// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The command's replies are private: a 🔒 reaction when run as text, or a DM when
///     <see cref="DirectMessageOnText" /> is set. Without the attribute, replies are public. A command whose privacy
///     depends on data passes a privacy function to the runner instead, and doesn't carry this attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PrivateReplyAttribute : Attribute
{
    public bool DirectMessageOnText { get; init; }

    public Privacy Privacy =>
        this.DirectMessageOnText ? Privacy.PrivateByDirectMessage : Privacy.Private;
}
