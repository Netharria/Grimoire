// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using LanguageExt;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>A stored warning: one key's occurrences, until a report shows them.</summary>
public sealed record WarningOccurrence(
    long Id,
    AlertKey Key,
    AlertType Type,
    Option<string> Discriminator,
    Option<ExceptionTypeName> ExceptionType,
    OccurrenceCount Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string Sample,
    Seq<GuildId> Guilds,
    AlertState State
);
