// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared;

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Logging.Settings;

public sealed record ReactionWindowInput(ModeratorCallInput Call, int Seconds);

/// <summary>A reaction removal window change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record ReactionWindowRequest
{
    private ReactionWindowRequest(ModeratorCall call, QuickRemovalWindow window)
    {
        Call = call;
        Window = window;
    }

    public ModeratorCall Call { get; }
    public QuickRemovalWindow Window { get; }

    /// <summary>Pure and applicative: the call, and the window within its limits.</summary>
    [Pure]
    public static Validation<Error, ReactionWindowRequest> Validate(Invocation invocation, ReactionWindowInput input) =>
        (ModeratorCall.Of(invocation, input.Call), QuickRemovalWindow.Create(input.Seconds))
        .Apply((call, window) => new ReactionWindowRequest(call, window))
        .As();
}

public static class SetReactionWindow<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ReactionWindowRequest request) =>
        Settings<RT>.Update<MessageLogConfig>(request.Call,
                config => Fin.Succ(config with { QuickRemoval = request.Window }))
            .Map(write => SetReactionWindow.Render(request, write.Match(_ => true, () => false)));
}

public static class SetReactionWindow
{
    /// <summary>Green and logged when the window changed; yellow, saying it's already so, when it didn't.</summary>
    [Pure]
    public static Reply Render(ReactionWindowRequest request, bool changed)
    {
        var length = SettingsHistoryView.Duration(request.Window.Value);
        return changed
            ? Reply.Of(GrimoireColor.Green,
                    $"Reactions removed within {length} of being added are now logged.")
                .Logged(GuildLogMessage.Text(request.Call.Guild, GuildLogType.Moderation, request.Call.At,
                    $"{MentionText.Of(request.Call.Acting.Moderator)} set the reaction removal window to {length}.",
                    GrimoireColor.Purple))
            : Reply.Of(GrimoireColor.Yellow, $"Reactions removed within {length} of being added were already logged.");
    }
}
