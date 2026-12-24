// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

public readonly record struct MessageContent
{
    private MessageContent(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    internal static MessageContent FromDatabase(string content) => new(content);

    public static Validation<Error, MessageContent> Create(string? content)
    {
        if (content is null)
            return new Invalid("Message content is missing.");
        if (content.Length > 4000)
            return new Invalid("Message content cannot exceed 4000 characters.");
        return Success<Error, MessageContent>(new MessageContent(content));
    }

    [Pure]
    public bool Equals(MessageContent other, StringComparison comparison) =>
        string.Equals(this.Value, other.Value, comparison);

    public override string ToString() => this.Value;
}
