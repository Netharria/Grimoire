// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>A deleted channel's or role's name for the wording. Pure.</summary>
public static class DeletedNames
{
    /// <summary>The name; None when Discord sent none or an empty one.</summary>
    [Pure]
    public static Option<string> Of(string? name) =>
        Optional(name).Filter(found => found.Length > 0);
}
