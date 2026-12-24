// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>What Discord identifies an avatar by, whatever its URL's size or format.</summary>
public closed record AvatarKey
{
    /// <summary>The key of a Discord CDN avatar URL; None for anything else. The extension and query don't count.</summary>
    [Pure]
    public static Option<AvatarKey> Of(AvatarUrl url)
    {
        if (!Uri.TryCreate(url.Value, UriKind.Absolute, out var uri))
            return None;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments switch
        {
            ["avatars", _, var file] => Stem(file).Map(hash => new User(hash).As()),
            ["guilds", _, "users", _, "avatars", var file] => Stem(file)
                .Map(hash => new Guild(hash).As()),
            ["embed", "avatars", var file] => Stem(file)
                .Bind(stem =>
                    int.TryParse(
                        stem,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var number
                    )
                        ? Some(new Default(number).As())
                        : None
                ),
            _ => None,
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

    /// <summary>This case as a <see cref="AvatarKey" />.</summary>
    public AvatarKey As() => this;
}

public readonly record struct AvatarUrl
{
    private AvatarUrl(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>The value Discord sent, as it is.</summary>
    public static AvatarUrl FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static AvatarUrl FromDatabase(string value) => new(value);

    [Pure]
    public bool Equals(AvatarUrl other, StringComparison comparison) =>
        string.Equals(this.Value, other.Value, comparison);

    public override string ToString() => this.Value;
}
