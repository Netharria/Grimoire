// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Telemetry;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     A moderation length as typed, unparsed: "5m", "2 hours". The command's validation parses it with
///     <see cref="ModerationDuration.Parse" />.
/// </summary>
public readonly record struct DurationText(string Value) : ISpanOption
{
    /// <summary>The parsed length in seconds, or <c>invalid</c>; never the text, which can be a reason's first word.</summary>
    public Seq<OptionTag> SpanTags =>
        ModerationDuration
            .Parse(this.Value)
            .Match(
                Succ: duration => Seq(new OptionTag("seconds", duration.Value.TotalSeconds)),
                Fail: _ => Seq(OptionTag.Of("invalid"))
            );
}
