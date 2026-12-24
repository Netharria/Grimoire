// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using LanguageExt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     Where a button, menu or modal submit meets DSharpPlus. A feature's handler passes its route table; an
///     interaction whose custom id isn't one of its routes is left alone, for another handler. It never throws to
///     DSharpPlus.
/// </summary>
public sealed partial class InteractionRunner(
    GrimoireEnv env,
    IHostApplicationLifetime lifetime,
    ILogger<InteractionRunner> logger
)
{
    /// <summary>A button press or a menu choice.</summary>
    public Task Run(
        ComponentInteractionCreatedEventArgs args,
        Func<InteractionId, Seq<string>, Option<InteractionRoute<GrimoireRuntime>>> routes
    ) =>
        this.Run(
            args.Interaction,
            InteractionSource.Component,
            toSeq(args.Values ?? []),
            [],
            routes
        );

    /// <summary>A modal's submit; its text inputs become the interaction's fields.</summary>
    public Task Run(
        ModalSubmittedEventArgs args,
        Func<InteractionId, Seq<string>, Option<InteractionRoute<GrimoireRuntime>>> routes
    ) =>
        this.Run(
            args.Interaction,
            InteractionSource.Modal,
            [],
            toHashMap(
                args.Values.Values.OfType<TextInputModalSubmission>()
                    .Select(input => (input.CustomId, input.Value ?? string.Empty))
            ),
            routes
        );

    private Task Run(
        DiscordInteraction interaction,
        InteractionSource source,
        Seq<string> values,
        HashMap<string, string> fields,
        Func<InteractionId, Seq<string>, Option<InteractionRoute<GrimoireRuntime>>> routes
    ) =>
        (
            from id in InteractionId.Parse(interaction.Data?.CustomId)
            from route in routes(id, values)
            select (id, route)
        ).Match(
            found =>
                this.Execute(
                    new Interaction(
                        InvocationOf(interaction, found.route.Name),
                        found.id,
                        source,
                        interaction.Message is not null,
                        values,
                        fields,
                        MemberOf(interaction)
                    )
                    {
                        ResolvedRoles = toSet(interaction.Data?.Resolved?.Roles?.Keys ?? []),
                    },
                    interaction,
                    found.route
                ),
            () => Task.CompletedTask
        );

    private async Task Execute(
        Interaction value,
        DiscordInteraction interaction,
        InteractionRoute<GrimoireRuntime> route
    )
    {
        using var linkedEnvIO = LinkedEnvIO.To(lifetime.ApplicationStopping);
        var result = await InteractionBoundary<GrimoireRuntime>
            .Run(value, new LiveInteractionIO(interaction), route)
            .RunAsync(new GrimoireRuntime(env), linkedEnvIO.Env);
        if (result is Fin<CommandOutcome>.Fail(var error))
            LogBoundaryFailed(
                logger,
                Boundary<GrimoireRuntime>.ExceptionOf(error).OrNull(),
                route.Name,
                error.Message
            );
    }

    internal static Invocation InvocationOf(DiscordInteraction interaction, string route) =>
        new(
            $"interaction {route}",
            InvocationKind.Slash,
            Optional(interaction.GuildId).Map(id => new GuildId(id)),
            new ChannelId(interaction.ChannelId),
            new UserId(interaction.User.Id),
            (interaction.User as DiscordMember)?.Permissions ?? DiscordPermissions.None,
            interaction.CreationTimestamp
        );

    private static Option<MemberSnapshot> MemberOf(DiscordInteraction interaction) =>
        interaction.User is DiscordMember member ? Some(MemberSnapshot.From(member)) : None;

    [LoggerMessage(
        LogLevel.Error,
        "The interaction boundary for {Route} failed without reporting: {Reason}"
    )]
    private static partial void LogBoundaryFailed(
        ILogger logger,
        Exception? exception,
        string route,
        string reason
    );
}
