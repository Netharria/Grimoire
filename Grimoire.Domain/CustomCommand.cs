// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using JetBrains.Annotations;

namespace Grimoire.Domain;

[UsedImplicitly]
public abstract record CustomCommand
{
    public required CustomCommandName Name { get; init; }
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required CustomCommandContent Content { get; init; }
    public ModeratorId? ModeratorId { get; init; }
    public ICollection<CustomCommandRole> Roles { get; protected init; } = [];

    /// <summary>
    ///     A copy to save as the newest version: the same type, content and roles, set by <paramref name="moderatorId" />
    ///     at <paramref name="createdAt" />. Each role is copied with the new time and without its link to the original
    ///     version. Used by /Commands Revert.
    /// </summary>
    public CustomCommand AsNewVersion(ModeratorId moderatorId, DateTimeOffset createdAt)
        => this with
        {
            CreatedAt = createdAt,
            ModeratorId = moderatorId,
            Roles = [.. Roles.Select(role => role with { CreatedAt = createdAt, CustomCommand = null })]
        };

    /// <summary>
    ///     The roles of a new command: only allow roles may use it (none means everyone), and deny roles never may.
    /// </summary>
    protected static List<CustomCommandRole> BuildRoles(IEnumerable<RoleId> allowRoleIds,
        IEnumerable<RoleId> denyRoleIds, CustomCommandName name, GuildId guildId, DateTimeOffset createdAt)
        =>
        [
            .. allowRoleIds.Select(CustomCommandRole (roleId) => new CustomCommandAllowRole
            {
                RoleId = roleId, Name = name, GuildId = guildId, CreatedAt = createdAt
            }),
            .. denyRoleIds.Select(CustomCommandRole (roleId) => new CustomCommandDenyRole
            {
                RoleId = roleId, Name = name, GuildId = guildId, CreatedAt = createdAt
            })
        ];
}

public readonly record struct CustomCommandName
{
    private CustomCommandName(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps a stored value as it is, without validating it.</summary>
    internal static CustomCommandName FromDatabase(string value) => new(value);

    public override string ToString() => Value;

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
        Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps a stored value as it is, without validating it.</summary>
    internal static CustomCommandEmbedColor FromDatabase(string value) => new(value);

    public override string ToString() => Value;

    [GeneratedRegex(@"^[0-9A-Fa-f]{6}$", RegexOptions.None, 1000)]
    private static partial Regex ValidHexColor();

    public static Validation<Error, CustomCommandEmbedColor> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Invalid("A value for command embed color must be provided.");
        var str = value.Trim();
        if (str.StartsWith('#')) str = str[1..];
        return ValidHexColor().IsMatch(str)
            ? Success<Error, CustomCommandEmbedColor>(new CustomCommandEmbedColor(str.ToUpperInvariant()))
            : new Invalid("A command embed color must be a 6 character hex color code.");
    }
}

public sealed record TextCustomCommand : CustomCommand
{
    public static TextCustomCommand Create(
        CustomCommandName name,
        GuildId guildId,
        CustomCommandContent content,
        IEnumerable<RoleId> allowRoleIds,
        IEnumerable<RoleId> denyRoleIds,
        ModeratorId moderatorId,
        DateTimeOffset createdAt)
        => new()
        {
            Name = name,
            GuildId = guildId,
            CreatedAt = createdAt,
            Content = content,
            ModeratorId = moderatorId,
            Roles = BuildRoles(allowRoleIds, denyRoleIds, name, guildId, createdAt)
        };
}

public sealed record EmbedCustomCommand : CustomCommand
{
    public CustomCommandEmbedColor? EmbedColor { get; init; }

    public static EmbedCustomCommand Create(
        CustomCommandName name,
        GuildId guildId,
        CustomCommandContent content,
        CustomCommandEmbedColor? embedColor,
        IEnumerable<RoleId> allowRoleIds,
        IEnumerable<RoleId> denyRoleIds,
        ModeratorId moderatorId,
        DateTimeOffset createdAt)
        => new()
        {
            Name = name,
            GuildId = guildId,
            CreatedAt = createdAt,
            Content = content,
            EmbedColor = embedColor,
            ModeratorId = moderatorId,
            Roles = BuildRoles(allowRoleIds, denyRoleIds, name, guildId, createdAt)
        };
}

public readonly record struct CustomCommandContent
{
    private CustomCommandContent(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>
    ///     Wraps a stored value as it is: neither validated nor unescaped by <see cref="Create" />'s rules.
    /// </summary>
    internal static CustomCommandContent FromDatabase(string value) => new(value);

    /// <summary>The longest text a plain message command may have: a Discord message's limit.</summary>
    public const int PlainMaxLength = 2000;

    /// <summary>The longest text an embed command may have: a modal text input's limit.</summary>
    public const int EmbedMaxLength = 4000;

    /// <summary>
    ///     Not blank, with <c>\n</c> typed as a line break, and at most <see cref="PlainMaxLength" /> characters for a
    ///     plain message or <see cref="EmbedMaxLength" /> for an embed.
    /// </summary>
    public static Validation<Error, CustomCommandContent> Create(string? value, bool embed = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Invalid("Command content cannot be empty.");
        var unescaped = value.Replace(@"\n", "\n");
        if (string.IsNullOrWhiteSpace(unescaped))
            return new Invalid("Command content cannot be empty.");
        var limit = embed ? EmbedMaxLength : PlainMaxLength;
        return unescaped.Length > limit
            ? new Invalid(embed
                ? $"An embed command cannot exceed {EmbedMaxLength} characters."
                : $"A plain message command cannot exceed {PlainMaxLength} characters. "
                  + $"An embed may have up to {EmbedMaxLength}.")
            : Success<Error, CustomCommandContent>(new CustomCommandContent(unescaped));
    }

    public override string ToString() => Value;
}
