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

/// <summary><c>/Commands Learn</c>'s options, as typed.</summary>
public sealed record LearnInput(
    ModeratorCallInput Call,
    string Name,
    bool IsBuiltIn,
    string Content,
    bool Embed,
    Option<string> Colour,
    bool RestrictedUse,
    Seq<RoleId> Roles);

/// <summary>A command to save as the newest version of its name.</summary>
public sealed record LearnRequest
{
    private LearnRequest(ModeratorCall call, LearnedCommand command)
    {
        Call = call;
        Command = command;
    }

    public ModeratorCall Call { get; }
    public LearnedCommand Command { get; }

    /// <summary>
    ///     The name, its content for its format and the colour; with <c>restricted_use</c> the roles are the only ones
    ///     who may use it (one at least), otherwise the ones who may not. Pure.
    /// </summary>
    [Pure]
    public static Validation<Error, LearnRequest> Validate(Invocation invocation, LearnInput input) =>
        from call in ModeratorCall.Of(invocation, input.Call)
        from name in Name(input)
        from format in Format(input)
        from content in CustomCommandContent.Create(input.Content, input.Embed)
        from access in Access(input)
        select new LearnRequest(call, new LearnedCommand(name, format, content, access, call.Acting.Actor, call.At));

    private static Validation<Error, CustomCommandName> Name(LearnInput input) =>
        CustomCommandName.Create(input.Name).Bind(name => input.IsBuiltIn
            ? Fail<Error, CustomCommandName>(new Invalid(CustomCommandEmbeds.BuiltIn(name)))
            : Success<Error, CustomCommandName>(name));

    /// <summary>A colour given for a plain message is refused.</summary>
    private static Validation<Error, CommandFormat> Format(LearnInput input) =>
        (input.Embed, input.Colour.Case) switch
        {
            (false, string) => Fail<Error, CommandFormat>(new Invalid(
                "An embed color only applies to an embed. Set embed to true, or leave out the color.")),
            (false, _) => Success<Error, CommandFormat>(CommandFormat.PlainText),
            (true, string colour) => CustomCommandEmbedColor.Create(colour)
                .Map(CommandFormat (valid) => new CommandFormat.Embed(Some(valid))),
            _ => Success<Error, CommandFormat>(new CommandFormat.Embed(None))
        };

    private static Validation<Error, CommandAccess> Access(LearnInput input)
    {
        var roles = toHashSet(input.Roles);
        return input.RestrictedUse switch
        {
            true when roles.IsEmpty => Fail<Error, CommandAccess>(
                new Invalid("A restricted command must have at least one permission role.")),
            true => Success<Error, CommandAccess>(new CommandAccess(roles, [])),
            false => Success<Error, CommandAccess>(new CommandAccess([], roles))
        };
    }
}

/// <summary><c>/Commands Learn</c>: one write, then the catalog is reloaded on its next read.</summary>
public static class LearnCommand<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(LearnRequest request) =>
        from saving in Db<RT>.WriteReturning<CustomCommandSql.Saving>(
            CustomCommandSql.Save(request.Call.Guild, request.Command, SaveBasis.Anything))
        from _ in CommandCatalog<RT>.Forget(request.Call.Guild)
        from __ in CustomCommandTelemetry<RT>.Saved(saving.Existed)
        select CustomCommandEmbeds.Learned(request.Call, request.Command.Name, saving.Existed);
}
