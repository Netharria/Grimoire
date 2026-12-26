// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands;

/// <summary>Finds a command the member can see, or fails with "No command named `x` exists."</summary>
public static class VisibleCommand<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>
{
    public static Eff<RT, LearnedCommand> Find(UsageRequest request, CustomCommandName name) =>
        CommandCatalog<RT>
            .Find(request.Guild, name)
            .Bind(found =>
                found
                    .Filter(request.Viewer.Sees)
                    .Match(Eff<RT, LearnedCommand>.Pure, () =>
                        Eff<RT, LearnedCommand>.Fail(
                            new NotFound(CustomCommandEmbeds.NotFound(name))
                        )
                    )
            );
}

/// <summary>A member asking about one command, or (no name) every command.</summary>
public sealed record UsageRequest
{
    private UsageRequest(
        GuildId guild,
        CommandViewer viewer,
        Option<CustomCommandName> name,
        DateTimeOffset at
    )
    {
        this.Guild = guild;
        this.Viewer = viewer;
        this.Name = name;
        this.At = at;
    }

    public GuildId Guild { get; }
    public CommandViewer Viewer { get; }
    public Option<CustomCommandName> Name { get; }
    public DateTimeOffset At { get; }

    [Pure]
    public static Validation<Error, UsageRequest> Validate(
        Invocation invocation,
        Option<MemberSnapshot> member,
        Option<CustomCommandName> name
    ) =>
        (
            from guild in invocation.Guild
            from invoker in member
            select new UsageRequest(
                guild,
                CommandViewer.Of(invocation, invoker),
                name,
                invocation.CreatedAt
            )
        ).ToValidation<Error>(new Invalid("This command only works in a server."));
}
