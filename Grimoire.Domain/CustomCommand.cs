// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;

namespace Grimoire.Domain;

public readonly record struct CustomCommandName
{
    private CustomCommandName(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps a stored value as it is, without validating it.</summary>
    internal static CustomCommandName FromDatabase(string value) => new(value);

    public override string ToString() => this.Value;

    /// <summary>Trimmed and lowercased: <c>!Hello</c> and <c>!hello</c> name the same command.</summary>
    public static Validation<Error, CustomCommandName> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Invalid("A value for command name must be provided.");
        var trimmed = value.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
            return new Invalid("A command name cannot contain spaces.");
        return trimmed.Length > 24
            ? new Invalid("A command name cannot be more than 24 characters in length.")
            : Success<Error, CustomCommandName>(new CustomCommandName(trimmed.ToLowerInvariant()));
    }
}

public readonly partial record struct CustomCommandEmbedColor
{
    private CustomCommandEmbedColor(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps a stored value as it is, without validating it.</summary>
    internal static CustomCommandEmbedColor FromDatabase(string value) => new(value);

    public override string ToString() => this.Value;

    [GeneratedRegex(@"^[0-9A-Fa-f]{6}$", RegexOptions.None, 1000)]
    private static partial Regex ValidHexColor();

    public static Validation<Error, CustomCommandEmbedColor> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Invalid("A value for command embed color must be provided.");
        var str = value.Trim();
        if (str.StartsWith('#'))
            str = str[1..];
        return ValidHexColor().IsMatch(str)
            ? Success<Error, CustomCommandEmbedColor>(
                new CustomCommandEmbedColor(str.ToUpperInvariant())
            )
            : new Invalid("A command embed color must be a 6 character hex color code.");
    }
}

public readonly record struct CustomCommandContent
{
    /// <summary>The longest text a plain message command may have: a Discord message's limit.</summary>
    public const int PlainMaxLength = 2000;

    /// <summary>The longest text an embed command may have: a modal text input's limit.</summary>
    public const int EmbedMaxLength = 4000;

    private CustomCommandContent(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>
    ///     Wraps a stored value as it is, without validating it.
    /// </summary>
    internal static CustomCommandContent FromDatabase(string value) => new(value);

    /// <summary>
    ///     Not blank, kept exactly as typed, and at most <see cref="PlainMaxLength" /> characters for a plain message
    ///     or <see cref="EmbedMaxLength" /> for an embed.
    /// </summary>
    public static Validation<Error, CustomCommandContent> Create(string? value, ContentLimit limit)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Invalid("Command content cannot be empty.");
        var embed = limit is ContentLimit.Embed;
        return value.Length > (embed ? EmbedMaxLength : PlainMaxLength)
            ? new Invalid(
                embed
                    ? $"An embed command cannot exceed {EmbedMaxLength} characters."
                    : $"A plain message command cannot exceed {PlainMaxLength} characters. "
                        + $"An embed may have up to {EmbedMaxLength}."
            )
            : Success<Error, CustomCommandContent>(new CustomCommandContent(value));
    }

    public override string ToString() => this.Value;
}

/// <summary>Which length limit a custom command's text is checked against.</summary>
public enum ContentLimit
{
    /// <summary>A plain message: <see cref="CustomCommandContent.PlainMaxLength" /> characters.</summary>
    Plain,

    /// <summary>An embed's description: <see cref="CustomCommandContent.EmbedMaxLength" /> characters.</summary>
    Embed,
}
