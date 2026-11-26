// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Linq.Expressions;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Rows;
using Microsoft.EntityFrameworkCore;

namespace Grimoire.Settings.Services;

/// <summary>
///     What the state tables' bridge reads share (TD-1, spec 2.2, section 2.4). The state changes moved to the ported
///     SQL (specs 3.4, 3.5); the last, the spam filter's <c>AddMute</c>, went in spec 3.7.
/// </summary>
public sealed partial class SettingsModule
{
    private static readonly string[] _inForceStates = [nameof(ItemState.Pending), nameof(ItemState.Active)];

    private static Expression<Func<T, bool>> InForce<T>() where T : ItemRow
        => row => _inForceStates.Contains(row.State);
}
