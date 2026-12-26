// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling;

/// <summary>
///     Who sees <c>/Level</c> and <c>/Leaderboard</c>: everyone when a moderator asks or the command runs in the
///     server's user-command channel, otherwise only the member (a 🔒 reaction on text).
/// </summary>
public static class UserCommandPrivacy<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Privacy> Of(Invocation invocation) =>
        invocation.IsModerator
            ? Eff<RT, Privacy>.Pure(Privacy.Public)
            : invocation.Guild.Match(
                guild =>
                    Settings<RT>
                        .Read<GeneralConfig>(guild)
                        .Map(general =>
                            UserCommandPrivacy.Decide(
                                false,
                                invocation.Channel,
                                Optional(general.UserCommandChannel)
                            )
                        ),
                () => Eff<RT, Privacy>.Pure(Privacy.Private)
            );
}

/// <summary>The rule itself. Pure.</summary>
public static class UserCommandPrivacy
{
    [Pure]
    public static Privacy Decide(
        bool isModerator,
        ChannelId channel,
        Option<ChannelId> userCommandChannel
    ) =>
        isModerator || userCommandChannel.Exists(allowed => allowed == channel)
            ? Privacy.Public
            : Privacy.Private;
}
