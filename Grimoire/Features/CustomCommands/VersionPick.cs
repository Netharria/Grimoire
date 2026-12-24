// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     A version picker: the page of versions in its menu and the one picked. <see cref="OpenedAt" /> is the newest
///     version when the picker opened, which a restore must still find newest (or <see cref="Conflict" /> is set).
/// </summary>
/// <param name="Conflict">The newest version a refused restore found; the picker then offers "Restore anyway".</param>
public sealed record VersionPick(
    DraftToken Token,
    GuildId Guild,
    UserId Editor,
    CustomCommandName Name,
    DateTimeOffset OpenedAt,
    VersionPage Page,
    CommandVersion Picked,
    Option<SaveConflict> Conflict,
    DateTimeOffset TouchedAt
)
{
    /// <summary>The picked version is the one that was newest when the picker opened.</summary>
    public bool PickedIsCurrent => this.Picked.Command.CreatedAt == this.OpenedAt;

    /// <summary>A picker on the newest version of <paramref name="page" />, which must hold it. Pure.</summary>
    [Pure]
    public static VersionPick New(
        DraftToken token,
        ModeratorCall call,
        CommandVersion newest,
        VersionPage page
    ) =>
        new(
            token,
            call.Guild,
            call.Acting.Invoker.User.Id,
            newest.Command.Name,
            newest.Command.CreatedAt,
            page,
            newest,
            None,
            call.At
        );

    [Pure]
    public VersionPick WithPage(VersionPage page, DateTimeOffset at) =>
        this with
        {
            Page = page,
            TouchedAt = at,
        };

    [Pure]
    public VersionPick WithPicked(CommandVersion version, DateTimeOffset at) =>
        this with
        {
            Picked = version,
            Conflict = None,
            TouchedAt = at,
        };

    [Pure]
    public VersionPick WithConflict(SaveConflict newest, DateTimeOffset at) =>
        this with
        {
            Conflict = newest,
            TouchedAt = at,
        };
}

/// <summary>Up to <see cref="Size" /> versions, newest first, and how many the command has.</summary>
public sealed record VersionPage(Seq<VersionEntry> Entries, int Total)
{
    public bool HasOlder => this.Entries.Last.Exists(entry => entry.Number > 1);
    public bool HasNewer => this.Entries.Head.Exists(entry => entry.Number < this.Total);

    /// <summary>The highest number of the page before this one, toward the oldest.</summary>
    public int OlderFrom => this.Entries.Last.Map(entry => entry.Number - 1).IfNone(0);

    /// <summary>The highest number of the page after this one, toward the newest.</summary>
    public int NewerFrom =>
        this
            .Entries.Head.Map(entry => Math.Min(this.Total, entry.Number + Size))
            .IfNone(this.Total);

    /// <summary>A menu holds 25 entries: 23 versions and the two page entries.</summary>
    public const int Size = 23;

    [Pure]
    public Option<VersionEntry> Find(CustomCommandVersion version) =>
        this.Entries.Find(entry => entry.CreatedAt == version.CreatedAt);
}

/// <summary>A version as the menu lists it.</summary>
/// <param name="By">Its author's name; None for a version that recorded no moderator.</param>
/// <param name="Number">Its place among every version of the command, from 1, the oldest.</param>
public sealed record VersionEntry(DateTimeOffset CreatedAt, Option<string> By, int Number);

/// <summary>A version's key in a menu value: the ticks of its <c>CreatedAt</c>.</summary>
public readonly record struct CustomCommandVersion(DateTimeOffset CreatedAt)
{
    /// <summary>The menu value for this version.</summary>
    public string Value => this.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture);

    /// <summary>A number of ticks inside <see cref="DateTimeOffset" />'s range; anything else is None. Pure.</summary>
    [Pure]
    public static Option<CustomCommandVersion> Parse(string? ticks) =>
        long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value >= DateTimeOffset.MinValue.UtcTicks
        && value <= DateTimeOffset.MaxValue.UtcTicks
            ? Some(new CustomCommandVersion(new DateTimeOffset(value, TimeSpan.Zero)))
            : None;
}

/// <summary>One whole version and its number.</summary>
public sealed record CommandVersion(LearnedCommand Command, int Number);
