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

/// <summary>
///     Save and Save anyway: the draft written as the newest version, but only if the version newest when the editor
///     opened still is (Save anyway: whatever is newest). A refused save redraws the editor with "Save anyway".
/// </summary>
public static class SaveDraft<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, ICommandDraftsIO>,
    Has<Eff<RT>, ITelemetryIO>
{
    public const string NothingToSave = "Nothing to save.";

    public static Eff<RT, Answer> Save(Interaction interaction, ModeratorCall call) =>
        Run(interaction, call, false);

    public static Eff<RT, Answer> SaveAnyway(Interaction interaction, ModeratorCall call) =>
        Run(interaction, call, true);

    private static Eff<RT, Answer> Run(Interaction interaction, ModeratorCall call, bool force) =>
        EditDraft<RT>.DraftOf(interaction, call).Bind(found => found.Match(
            draft => Saving(draft, call, force),
            () => Eff<RT, Answer>.Pure(SessionAnswers<RT>.Close(EditDraft<RT>.Expired))));

    /// <summary>
    ///     An invalid draft is only redrawn (its problems shown); an unchanged one closes with nothing saved, unless a
    ///     refused save already offered "Save anyway".
    /// </summary>
    private static Eff<RT, Answer> Saving(CommandDraft draft, ModeratorCall call, bool force) =>
        draft.Validate(call).Match(
            Succ: version => !draft.Changed && draft.Conflict.IsNone
                ? CommandDrafts<RT>.Drop(new EditorSession.Editing(draft))
                    .Map(_ => SessionAnswers<RT>.Close(NothingToSave))
                : Write(draft, version, call, force),
            Fail: _ => SessionAnswers<RT>.Redraw(draft, call));

    private static Eff<RT, Answer> Write(CommandDraft draft, LearnedCommand version, ModeratorCall call,
        bool force) =>
        Db<RT>.WriteReturning<CustomCommandSql.Saving>(CustomCommandSql.Save(call.Guild, version,
                force ? SaveBasis.Anything : new SaveBasis.Newest(draft.OpenedAt)))
            .Bind(saving => saving.Saved
                ? Saved(draft, version, call, saving.Existed, force)
                : Refused(draft, saving, call));

    private static Eff<RT, Answer> Saved(CommandDraft draft, LearnedCommand version, ModeratorCall call,
        bool existed, bool force) =>
        from _ in CommandCatalog<RT>.Forget(call.Guild)
        from __ in CommandDrafts<RT>.Drop(new EditorSession.Editing(draft))
        from ___ in CustomCommandTelemetry<RT>.Saved(force ? CommandSave.Forced
            : existed ? CommandSave.Updated
            : CommandSave.Added)
        select new Answer.Update(EditorView.Saved(version, call.Acting.Invoker.User.Id, call.Guild))
            .Logged(CustomCommandEmbeds.Saved(call, version, existed));

    private static Eff<RT, Answer> Refused(CommandDraft draft, CustomCommandSql.Saving saving, ModeratorCall call) =>
        from _ in CustomCommandTelemetry<RT>.Saved(CommandSave.Changed)
        from answer in SessionAnswers<RT>.Redraw(
            draft.WithConflict(new SaveConflict(Optional(saving.Newest)), call.At), call)
        select answer;
}
