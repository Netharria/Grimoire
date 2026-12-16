// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using JetBrains.Annotations;

namespace Grimoire.Domain;

[UsedImplicitly]
public sealed record Avatar
{
    public required AvatarFileName FileName { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
}

public readonly record struct AvatarFileName
{
    private AvatarFileName(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Wraps the value as given, without validating it.</summary>
    public static AvatarFileName Create(string value) => new(value);

    [Pure]
    public bool Equals(AvatarFileName other, StringComparison comparison)
        => string.Equals(Value, other.Value, comparison);

    public override string ToString() => Value;
}

/// <summary>What Discord identifies an avatar by, whatever its URL's size or format.</summary>
public abstract record AvatarKey
{
    private AvatarKey()
    {
    }

    /// <summary>The key of a Discord CDN avatar URL; None for anything else. The extension and query don't count.</summary>
    [Pure]
    public static Option<AvatarKey> Of(AvatarFileName url)
    {
        if (!Uri.TryCreate(url.Value, UriKind.Absolute, out var uri))
            return None;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments switch
        {
            ["avatars", _, var file] => Stem(file).Map(hash => (AvatarKey)new User(hash)),
            ["guilds", _, "users", _, "avatars", var file] => Stem(file).Map(hash => (AvatarKey)new Guild(hash)),
            ["embed", "avatars", var file] => Stem(file)
                .Bind(stem => int.TryParse(stem, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                    ? Some((AvatarKey)new Default(number))
                    : None),
            _ => None
        };
    }

    /// <summary>The file name without its extension; None when that leaves nothing.</summary>
    private static Option<string> Stem(string file) =>
        Path.GetFileNameWithoutExtension(file) is { Length: > 0 } stem ? Some(stem) : None;

    /// <summary>The user's own avatar: <c>avatars/{user}/{hash}</c>.</summary>
    public sealed record User(string Hash) : AvatarKey;

    /// <summary>A server avatar: <c>guilds/{guild}/users/{user}/avatars/{hash}</c>.</summary>
    public sealed record Guild(string Hash) : AvatarKey;

    /// <summary>Discord's default avatar: <c>embed/avatars/{number}.png</c>.</summary>
    public sealed record Default(int Number) : AvatarKey;
}
