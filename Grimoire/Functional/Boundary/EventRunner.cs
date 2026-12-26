// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using LanguageExt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Boundary;

public sealed partial class EventRunner(
    GrimoireEnv env,
    IHostApplicationLifetime lifetime,
    ILogger<EventRunner> logger
)
{
    public Task Run(
        string handler,
        Option<GuildId> guild,
        Func<Eff<GrimoireRuntime, Unit>> effect
    ) =>
        this.Execute(
            handler,
            EventBoundary<GrimoireRuntime>.Run(
                handler,
                guild,
                Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => effect())
            )
        );

    /// <summary>A handler made of steps, each reported by its name (<see cref="EventBoundary{RT}.RunSteps" />).</summary>
    public Task RunSteps(
        string handler,
        Option<GuildId> guild,
        Func<Eff<GrimoireRuntime, Seq<StepFailure>>> steps
    ) =>
        this.Execute(
            handler,
            EventBoundary<GrimoireRuntime>.RunSteps(
                handler,
                guild,
                Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => steps())
            )
        );

    private async Task Execute(string handler, Eff<GrimoireRuntime, CommandOutcome> boundary)
    {
        using var linkedEnvIO = LinkedEnvIO.To(lifetime.ApplicationStopping);
        var envIO = linkedEnvIO.Env;
        var result = await boundary.RunAsync(new GrimoireRuntime(env), envIO);
        if (result is Fin<CommandOutcome>.Fail(var error))
            LogBoundaryFailed(
                logger,
                Boundary<GrimoireRuntime>.ExceptionOf(error).OrNull(),
                handler,
                error.Message
            );
    }

    [LoggerMessage(
        LogLevel.Error,
        "The event boundary for {HandlerName} failed without reporting: {Reason}"
    )]
    private static partial void LogBoundaryFailed(
        ILogger logger,
        Exception? exception,
        string handlerName,
        string reason
    );
}
