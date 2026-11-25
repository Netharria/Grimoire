// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The input checks the moderation commands share (spec 3.3, section 3.1). Pure. The guild is checked by
///     <see cref="ModeratorCall.Of" /> (spec 3.5b).
/// </summary>
public static class ModerationChecks
{
    /// <summary>Acting on yourself is always refused (Q32), with today's "You can't {action} yourself.".</summary>
    [Pure]
    public static Validation<Error, UserId> NotSelf(Invocation invocation, UserId target, string action) =>
        target == invocation.User
            ? Fail<Error, UserId>(new Invalid($"You can't {action} yourself."))
            : Success<Error, UserId>(target);

    /// <summary>
    ///     A blank reason means no reason (Q30). Anything else is trimmed and checked: slash caps it at 1000, text
    ///     doesn't, so a longer one gets ModerationReason's own message.
    /// </summary>
    [Pure]
    public static Validation<Error, Option<ModerationReason>> OptionalReason(string? reason) =>
        ModerationReason.CreateIfNotBlank(reason);

    /// <summary>The message for a blank reason where one is required.</summary>
    public const string EmptyReason = "The reason can't be empty.";

    /// <summary>
    ///     A reason that must be given: /Warn (C10), /Pardon and /Reason. Blank is refused, not taken as none (M-7).
    ///     Slash caps it at 1000; text doesn't, so a longer one gets ModerationReason's own message.
    /// </summary>
    [Pure]
    public static Validation<Error, ModerationReason> RequiredReason(string reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? Fail<Error, ModerationReason>(new Invalid(EmptyReason))
            : ModerationReason.Create(reason);
}
