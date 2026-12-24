// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>What changed between what's stored and what Discord shows. Names compare ordinally. Pure.</summary>
public static class ProfileDiff
{
    [Pure]
    public static Seq<ProfileChange> Of(StoredProfile stored, MemberProfile now, DiffMode mode) =>
        UsernameChange(stored.Username, now, mode)
            .ToSeq()
            .Concat(DisplayNameChange(stored.DisplayName, now, mode).ToSeq())
            .Concat(AvatarChange(stored.Avatar, now, mode).ToSeq());

    private static Option<ProfileChange> UsernameChange(
        Option<Username> stored,
        MemberProfile now,
        DiffMode mode
    ) =>
        stored.Match(
            None: () => Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Username)),
            Some: before =>
                before.Value == now.Username.Value
                    ? None
                    : Some(
                        Logged(
                            mode,
                            ProfileField.Username,
                            new ProfileChange.UsernameChanged(before, now.Username)
                        )
                    )
        );

    private static ProfileChange Logged(DiffMode mode, ProfileField field, ProfileChange change) =>
        mode is DiffMode.Update ? change : new ProfileChange.Silent(field);

    private static Option<ProfileChange> DisplayNameChange(
        StoredDisplayName stored,
        MemberProfile now,
        DiffMode mode
    ) =>
        stored switch
        {
            StoredDisplayName.Name(var before) when before.Value == now.DisplayName.Value => None,
            StoredDisplayName.Name(var before) => Some(
                Logged(
                    mode,
                    ProfileField.DisplayName,
                    new ProfileChange.DisplayNameChanged(before, now.DisplayName)
                )
            ),
            StoredDisplayName.LegacyNoNickname when now.HasNickname => Some(
                Logged(
                    mode,
                    ProfileField.DisplayName,
                    new ProfileChange.DisplayNameChanged(None, now.DisplayName)
                )
            ),
            StoredDisplayName.Missing or StoredDisplayName.LegacyNoNickname => Some<ProfileChange>(
                new ProfileChange.Silent(ProfileField.DisplayName)
            ),
        };

    /// <summary>A stored or current URL with no key is recorded quietly.</summary>
    private static Option<ProfileChange> AvatarChange(
        Option<AvatarUrl> stored,
        MemberProfile now,
        DiffMode mode
    ) =>
        stored.Match(
            None: () => Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Avatar)),
            Some: before =>
                SameAvatar(before, now.Avatar) ? None
                : AvatarKey.Of(before).IsSome && AvatarKey.Of(now.Avatar).IsSome
                    ? Some(
                        Logged(
                            mode,
                            ProfileField.Avatar,
                            new ProfileChange.AvatarChanged(before, now.Avatar)
                        )
                    )
                : Some<ProfileChange>(new ProfileChange.Silent(ProfileField.Avatar))
        );

    /// <summary>Whether two avatar URLs show the same avatar: by key when both have one, else by text.</summary>
    [Pure]
    public static bool SameAvatar(AvatarUrl before, AvatarUrl after) =>
        before.Value == after.Value
        || (
            from first in AvatarKey.Of(before)
            from second in AvatarKey.Of(after)
            select first == second
        ).IfNone(false);
}

/// <summary>One value to record, and whether it's logged.</summary>
public closed record ProfileChange
{
    public abstract ProfileField Field { get; }

    public sealed record UsernameChanged(Username Before, Username After) : ProfileChange
    {
        public override ProfileField Field => ProfileField.Username;
    }

    /// <summary>A new display name. <paramref name="Before" /> is None when the stored row said "no nickname".</summary>
    public sealed record DisplayNameChanged(Option<DisplayName> Before, DisplayName After)
        : ProfileChange
    {
        public override ProfileField Field => ProfileField.DisplayName;
    }

    public sealed record AvatarChanged(AvatarUrl Before, AvatarUrl After) : ProfileChange
    {
        public override ProfileField Field => ProfileField.Avatar;
    }

    /// <summary>Recorded without a log: a first value, a sync, or an old row brought up to date.</summary>
    public sealed record Silent(ProfileField Recorded) : ProfileChange
    {
        public override ProfileField Field => this.Recorded;
    }

    /// <summary>This case as a <see cref="ProfileChange" />.</summary>
    public ProfileChange As() => this;
}

/// <summary>Whether changes are logged: a member update logs them; a join or the startup sync stores them quietly.</summary>
public enum DiffMode
{
    Update,
    Sync,
}
