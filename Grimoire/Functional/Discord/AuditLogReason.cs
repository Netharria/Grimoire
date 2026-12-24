// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Utilities;

namespace Grimoire.Functional.Discord;

/// <summary>A reason as Discord's audit log takes it. Pure.</summary>
public static class AuditLogReason
{
    /// <summary>The most characters Discord takes in an audit-log reason.</summary>
    public const int MaxLength = 512;

    /// <summary>The reason, cut to <see cref="MaxLength" /> with "…" when longer.</summary>
    [Pure]
    public static string Fit(string reason) => TextCut.To(reason, MaxLength);
}
