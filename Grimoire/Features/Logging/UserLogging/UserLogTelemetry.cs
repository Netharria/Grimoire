// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.UserLogging;

public static class UserLogTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The logged changes (<c>none</c> without any) and the quietly recorded ones, on the root.</summary>
    public static Eff<RT, Unit> Changes(Seq<ProfileChange> changes)
    {
        var logged = changes
            .Filter(change => change is not ProfileChange.Silent)
            .Map(change => change.Field);
        var silent = changes
            .Filter(change => change is ProfileChange.Silent)
            .Map(change => change.Field);
        var tags = silent.IsEmpty
            ? Tags.Of((UserLogTelemetry.UserChanges, UserLogTelemetry.TagOf(logged)))
            : Tags.Of(
                (UserLogTelemetry.UserChanges, UserLogTelemetry.TagOf(logged)),
                (UserLogTelemetry.UserSilent, UserLogTelemetry.TagOf(silent))
            );
        return Telemetry<RT>.Tag(tags);
    }

    /// <summary>Whether the last-known cache had the member: a tag on the root, and the counter.</summary>
    public static Eff<RT, Unit> Cache(bool hit)
    {
        var value = hit ? "hit" : "miss";
        return from _ in Telemetry<RT>.Tag(Tags.Of((UserLogTelemetry.UserCache, value)))
            from __ in Telemetry<RT>.Count(
                Counter.UserProfileCache,
                Tags.Of((UserLogTelemetry.UserCache, value))
            )
            select unit;
    }

    /// <summary>Counts one user the username backfill asked Discord about, by what came of it.</summary>
    public static Eff<RT, Unit> Backfilled(BackfillOutcome outcome) =>
        Telemetry<RT>.Count(
            Counter.UsernameBackfill,
            Tags.Of((UserLogTelemetry.BackfillOutcomeTag, UserLogTelemetry.TagOf(outcome)))
        );

    public static Eff<RT, Unit> Synced(int members, UserLogSql.RecordedCounts written) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (UserLogTelemetry.SyncMembers, members),
                (UserLogTelemetry.SyncUsernames, written.Usernames),
                (UserLogTelemetry.SyncDisplayNames, written.DisplayNames),
                (UserLogTelemetry.SyncAvatars, written.Avatars)
            )
        );

    public static Eff<RT, Unit> Invite(InviteUsed invite) =>
        Telemetry<RT>.Tag(Tags.Of((UserLogTelemetry.JoinInvite, invite.Tag)));

    public static Eff<RT, Unit> InviteSync(InviteSyncOutcome outcome) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (
                    UserLogTelemetry.InviteSync,
                    outcome switch
                    {
                        InviteSyncOutcome.Tracked => "tracked",
                        InviteSyncOutcome.CannotSee => "cannot_see",
                        _ => "gone",
                    }
                )
            )
        );

    /// <summary>Whether a tracked invite was marked gone.</summary>
    public static Eff<RT, Unit> InviteDeleted(bool marked) =>
        Telemetry<RT>.Tag(
            Tags.Of((UserLogTelemetry.InviteDeleted, marked ? "tracked" : "untracked"))
        );
}

/// <summary>Tag values. Pure.</summary>
public static class UserLogTelemetry
{
    public const string UserChanges = "grimoire.user.changes";
    public const string UserCache = "grimoire.user.cache";
    public const string BackfillOutcomeTag = "grimoire.user.backfill.outcome";
    public const string UserSilent = "grimoire.user.silent";
    public const string SyncMembers = "grimoire.user.sync.members";
    public const string SyncUsernames = "grimoire.user.sync.usernames";
    public const string SyncDisplayNames = "grimoire.user.sync.display_names";
    public const string SyncAvatars = "grimoire.user.sync.avatars";
    public const string JoinInvite = "grimoire.join.invite";
    public const string InviteSync = "grimoire.invite.sync";
    public const string InviteDeleted = "grimoire.invite.deleted";

    /// <summary>The fields in snake case, joined by commas; <c>none</c> for none.</summary>
    [Pure]
    public static string TagOf(Seq<ProfileField> fields) =>
        fields.IsEmpty ? "none" : string.Join(",", fields.Map(TagOf));

    [Pure]
    public static string TagOf(ProfileField field) =>
        field switch
        {
            ProfileField.Username => "username",
            ProfileField.DisplayName => "display_name",
            _ => "avatar",
        };

    /// <summary>The backfill outcome's tag value, in snake case.</summary>
    [Pure]
    public static string TagOf(BackfillOutcome outcome) =>
        outcome switch
        {
            BackfillOutcome.Recorded => "recorded",
            BackfillOutcome.Deleted => "deleted",
            BackfillOutcome.Unchanged => "unchanged",
            BackfillOutcome.Unknown => "unknown",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
        };
}
