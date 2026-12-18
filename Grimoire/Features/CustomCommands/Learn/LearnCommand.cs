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

namespace Grimoire.Features.CustomCommands.Learn;

/// <summary><c>/Commands Learn</c>'s name, as typed, and whether it's one of Grimoire's own commands.</summary>
public sealed record LearnInput(ModeratorCallInput Call, string Name, bool IsBuiltIn);

/// <summary>The command to open the editor on.</summary>
public sealed record LearnRequest
{
    private LearnRequest(ModeratorCall call, CustomCommandName name)
    {
        Call = call;
        Name = name;
    }

    public ModeratorCall Call { get; }
    public CustomCommandName Name { get; }

    /// <summary>A valid name that isn't one of Grimoire's own commands. Pure.</summary>
    [Pure]
    public static Validation<Error, LearnRequest> Validate(Invocation invocation, LearnInput input) =>
        from call in ModeratorCall.Of(invocation, input.Call)
        from name in CustomCommandName.Create(input.Name).Bind(name => input.IsBuiltIn
            ? Fail<Error, CustomCommandName>(new Invalid(CustomCommandEmbeds.BuiltIn(name)))
            : Success<Error, CustomCommandName>(name))
        select new LearnRequest(call, name);
}

/// <summary>
///     <c>/Commands Learn name</c>: a draft of the command as it is now, kept for the moderator. A new name opens the
///     modal for its text; an existing one opens the editor on its current version.
/// </summary>
public static class OpenEditor<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, ICommandDraftsIO>, Has<Eff<RT>, IDiscordIO>,
    Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Opening> Run(LearnRequest request) =>
        from current in CommandCatalog<RT>.Find(request.Call.Guild, request.Name)
        from roles in ExistingRoles<RT>.Of(request.Call.Guild, current.Map(command => command.Access))
        from token in CommandDrafts<RT>.NewToken
        let draft = CommandDraft.New(token, request.Call, request.Name, current, roles)
        from _ in CommandDrafts<RT>.Put(new EditorSession.Editing(draft), request.Call.At)
        select Opening(draft);

    private static Opening Opening(CommandDraft draft) =>
        draft.Current.IsSome
            ? new Opening.Message(EditorView.Of(draft))
            : new Opening.Modal(EditorView.Modal(draft));
}
