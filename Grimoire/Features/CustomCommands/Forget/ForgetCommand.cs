// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.Forget;

/// <summary>The command to forget, every version and every use.</summary>
public sealed record ForgetRequest(ModeratorCall Call, CustomCommandName Name);

/// <summary><c>/Commands Forget</c>: one statement; a name with nothing to delete was already forgotten.</summary>
public static class ForgetCommand<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(ForgetRequest request) =>
        Db<RT>.WriteReturning<int>(CustomCommandSql.Forget(request.Call.Guild, request.Name)).Bind(versions =>
            versions == 0
                ? Eff<RT, Reply>.Pure(CustomCommandEmbeds.AlreadyForgotten(request.Name))
                : CommandCatalog<RT>.Forget(request.Call.Guild)
                    .Map(_ => CustomCommandEmbeds.Forgotten(request.Call, request.Name)));
}
