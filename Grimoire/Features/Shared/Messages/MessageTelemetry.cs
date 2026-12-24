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

namespace Grimoire.Features.Shared.Messages;

public static class MessageTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>What became of the message and who posted it, on the root span.</summary>
    public static Eff<RT, Unit> Handled(MessageFate fate, Poster poster) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (MessageTelemetry.MessageFateTag, fate.Tag),
                (MessageTelemetry.MessagePoster, poster.Tag)
            )
        );
}

public static class MessageTelemetry
{
    public const string MessageFateTag = "grimoire.message.fate";
    public const string MessagePoster = "grimoire.message.poster";
    public const string SkipReasonTag = "grimoire.message.skip_reason";
}
