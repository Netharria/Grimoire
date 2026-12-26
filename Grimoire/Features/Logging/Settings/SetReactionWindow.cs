// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.Settings;

public partial class LogSettingsCommands
{
    public partial class Message
    {
        /// <summary><c>/Log Message ReactionWindow</c>: how soon after its add a removed reaction is logged.</summary>
        [UsedImplicitly]
        [Command("ReactionWindow")]
        [ModuleGate(Module.MessageLog)]
        [Description("Set how soon after it was added a removed reaction is logged.")]
        public Task ReactionWindowAsync(
            CommandContext ctx,
            [MinMaxValue(QuickRemovalWindow.MinSeconds, QuickRemovalWindow.MaxSeconds)]
            [Parameter("seconds")]
            [Description(
                "Removals within this many seconds of the reaction being added are logged (1 to 300)."
            )]
                int seconds
        ) =>
            runner.Run(
                ctx,
                (invocation, call) =>
                    ReactionWindowRequest.Validate(
                        invocation,
                        new ReactionWindowInput(call, seconds)
                    ),
                SetReactionWindow<CommandRuntime>.Run
            );
    }
}

public sealed record ReactionWindowInput(ModeratorCallInput Call, int Seconds);

/// <summary>A reaction removal window change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record ReactionWindowRequest
{
    private ReactionWindowRequest(ModeratorCall call, QuickRemovalWindow window)
    {
        this.Call = call;
        this.Window = window;
    }

    public ModeratorCall Call { get; }
    public QuickRemovalWindow Window { get; }

    /// <summary>Pure and applicative: the call, and the window within its limits.</summary>
    [Pure]
    public static Validation<Error, ReactionWindowRequest> Validate(
        Invocation invocation,
        ReactionWindowInput input
    ) =>
        (ModeratorCall.Of(invocation, input.Call), QuickRemovalWindow.Create(input.Seconds))
            .Apply((call, window) => new ReactionWindowRequest(call, window))
            .As();
}

public static class SetReactionWindow<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ReactionWindowRequest request) =>
        Settings<RT>
            .Update<MessageLogConfig>(request.Call, config =>
                Fin.Succ(config with { QuickRemoval = request.Window })
            )
            .Map(write => SetReactionWindow.Render(request, write.Match(_ => true, () => false)));
}

public static class SetReactionWindow
{
    /// <summary>Green and logged when the window changed; yellow, saying it's already so, when it didn't.</summary>
    [Pure]
    public static Reply Render(ReactionWindowRequest request, bool changed)
    {
        var length = DurationText.Of(request.Window.Value);
        return changed
            ? Reply
                .Of(
                    GrimoireColor.Green,
                    $"Reactions removed within {length} of being added are now logged."
                )
                .Logged(
                    GuildLogMessage.Text(
                        request.Call.Guild,
                        GuildLogType.Moderation,
                        request.Call.At,
                        $"{MentionText.Of(request.Call.Acting.Moderator)} set the reaction removal window to {length}.",
                        GrimoireColor.Purple
                    )
                )
            : Reply.Of(
                GrimoireColor.Yellow,
                $"Reactions removed within {length} of being added were already logged."
            );
    }
}
