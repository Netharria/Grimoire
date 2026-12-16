// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>A member as Discord shows them now, copied from DSharpPlus's member.</summary>
/// <param name="HasNickname">Whether <paramref name="DisplayName" /> is a server nickname.</param>
/// <param name="Avatar">The avatar shown in this guild: the server avatar, else the user's, else the default.</param>
/// <param name="UserAvatarUrl">The user's own avatar, for the username log.</param>
public sealed record MemberProfile(
    GuildId Guild,
    UserId User,
    Username Username,
    DisplayName DisplayName,
    bool HasNickname,
    AvatarFileName Avatar,
    string UserAvatarUrl)
{
    [Pure]
    public static MemberProfile From(GuildId guild, DiscordMember member) =>
        new(guild,
            member.GetUserId(),
            Username.Create(member.Username),
            DisplayName.FromDiscord(member.DisplayName),
            !string.IsNullOrWhiteSpace(member.Nickname),
            AvatarFileName.Create(member.DisplayAvatarUrl),
            member.AvatarUrl);
}

/// <summary>The value a history table holds.</summary>
public enum ProfileField
{
    Username,
    DisplayName,
    Avatar
}

/// <summary>The newest display name row: none, a row from before display names were recorded, or a name.</summary>
public abstract record StoredDisplayName
{
    private StoredDisplayName()
    {
    }

    public sealed record Missing : StoredDisplayName;

    /// <summary>A <c>null</c> row: the member had no nickname when it was recorded.</summary>
    public sealed record LegacyNoNickname : StoredDisplayName;

    public sealed record Name(DisplayName Value) : StoredDisplayName;
}

/// <summary>A member's values as last recorded: what the next update is compared against.</summary>
public sealed record StoredProfile(
    Option<Username> Username,
    StoredDisplayName DisplayName,
    Option<AvatarFileName> Avatar)
{
    /// <summary>What is stored once <paramref name="profile" /> is recorded.</summary>
    [Pure]
    public static StoredProfile Of(MemberProfile profile) =>
        new(profile.Username, new StoredDisplayName.Name(profile.DisplayName), profile.Avatar);
}

/// <summary>Whether changes are logged: a member update logs them; a join or the startup sync stores them quietly.</summary>
public enum DiffMode
{
    Update,
    Sync
}

/// <summary>One value to record, and whether it's logged.</summary>
public abstract record ProfileChange
{
    private ProfileChange()
    {
    }

    public abstract ProfileField Field { get; }

    public sealed record UsernameChanged(Username Before, Username After) : ProfileChange
    {
        public override ProfileField Field => ProfileField.Username;
    }

    /// <summary>A new display name. <paramref name="Before" /> is None when the stored row said "no nickname".</summary>
    public sealed record DisplayNameChanged(Option<DisplayName> Before, DisplayName After) : ProfileChange
    {
        public override ProfileField Field => ProfileField.DisplayName;
    }

    public sealed record AvatarChanged(AvatarFileName Before, AvatarFileName After) : ProfileChange
    {
        public override ProfileField Field => ProfileField.Avatar;
    }

    /// <summary>Recorded without a log: a first value, a sync, or an old row brought up to date.</summary>
    public sealed record Silent(ProfileField Recorded) : ProfileChange
    {
        public override ProfileField Field => Recorded;
    }
}

/// <summary>What changed between what's stored and what Discord shows. Names compare ordinally. Pure.</summary>
public static class ProfileDiff
{
    [Pure]
    public static Seq<ProfileChange> Of(StoredProfile stored, MemberProfile now, DiffMode mode) =>
        UsernameChange(stored.Username, now, mode)
            .ToSeq()
            .Concat(DisplayNameChange(stored.DisplayName, now, mode).ToSeq())
            .Concat(AvatarChange(stored.Avatar, now, mode).ToSeq());

    /// <summary>Whether two avatar URLs show the same avatar: by key when both have one, else by text.</summary>
    [Pure]
    public static bool SameAvatar(AvatarFileName before, AvatarFileName after) =>
        (from first in AvatarKey.Of(before)
            from second in AvatarKey.Of(after)
            select first == second)
        .IfNone(() => before.Value == after.Value);

    private static Option<ProfileChange> UsernameChange(Option<Username> stored, MemberProfile now, DiffMode mode) =>
        stored.Match(
            None: () => Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Username)),
            Some: before => before.Value == now.Username.Value
                ? None
                : Some(Logged(mode, ProfileField.Username, new ProfileChange.UsernameChanged(before, now.Username))));

    private static Option<ProfileChange>
        DisplayNameChange(StoredDisplayName stored, MemberProfile now, DiffMode mode) =>
        stored switch
        {
            StoredDisplayName.Name(var before) when before.Value == now.DisplayName.Value => None,
            StoredDisplayName.Name(var before) => Some(Logged(mode, ProfileField.DisplayName,
                new ProfileChange.DisplayNameChanged(before, now.DisplayName))),
            StoredDisplayName.LegacyNoNickname when now.HasNickname => Some(Logged(mode, ProfileField.DisplayName,
                new ProfileChange.DisplayNameChanged(None, now.DisplayName))),
            _ => Some<ProfileChange>(new ProfileChange.Silent(ProfileField.DisplayName))
        };

    /// <summary>A stored or current URL with no key is recorded quietly.</summary>
    private static Option<ProfileChange>
        AvatarChange(Option<AvatarFileName> stored, MemberProfile now, DiffMode mode) =>
        stored.Match(
            None: () => Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Avatar)),
            Some: before => SameAvatar(before, now.Avatar)
                ? None
                : AvatarKey.Of(before).IsSome && AvatarKey.Of(now.Avatar).IsSome
                    ? Some(Logged(mode, ProfileField.Avatar, new ProfileChange.AvatarChanged(before, now.Avatar)))
                    : Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Avatar)));

    private static ProfileChange Logged(DiffMode mode, ProfileField field, ProfileChange change) =>
        mode is DiffMode.Update ? change : new ProfileChange.Silent(field);
}
