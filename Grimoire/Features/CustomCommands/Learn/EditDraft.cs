// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.Learn;

/// <summary>
///     The editor's buttons, menus and modal: each finds the moderator's draft, makes one change and redraws the
///     editor. A draft that expired or was replaced closes the message instead.
/// </summary>
public static class EditDraft<RT> where RT : Has<Eff<RT>, ICommandDraftsIO>
{
    public const string Expired = "This draft expired. Run /Commands Learn again.";

    /// <summary>Edit text: the text modal, filled with the draft's text.</summary>
    public static Eff<RT, Answer> Edit(Interaction interaction, ModeratorCall call) =>
        DraftOf(interaction, call).Map(found => found.Match(
            draft => (Answer)new Answer.Modal(EditorView.Modal(draft)),
            () => Close(Expired)));

    /// <summary>
    ///     The text modal's submit: the text as typed. An expired draft's answer hands the typed text back, so it
    ///     isn't lost.
    /// </summary>
    public static Eff<RT, Answer> Submit(Interaction interaction, ModeratorCall call) =>
        DraftOf(interaction, call).Bind(found => found.Match(
            draft => Change(draft, new DraftChange.Text(interaction.Field(EditorView.TextField)), call),
            () => Eff<RT, Answer>.Pure(new Answer.Update(
                EditorView.ExpiredWith(Expired, interaction.Field(EditorView.TextField))))));

    /// <summary>Embed colour: the colour modal, filled with the draft's colour.</summary>
    public static Eff<RT, Answer> Colour(Interaction interaction, ModeratorCall call) =>
        DraftOf(interaction, call).Map(found => found.Match(
            draft => (Answer)new Answer.Modal(EditorView.ColourModal(draft)),
            () => Close(Expired)));

    /// <summary>The colour modal's submit: the colour as typed.</summary>
    public static Eff<RT, Answer> ColourSubmit(Interaction interaction, ModeratorCall call) =>
        Changing(interaction, call, new DraftChange.Colour(interaction.Field(EditorView.ColourField)));

    /// <summary>The format menu.</summary>
    public static Eff<RT, Answer> Format(Interaction interaction, ModeratorCall call) =>
        Changing(interaction, call, new DraftChange.Format(interaction.Values.Head.Exists(value =>
            value == EditorIds.Embed)
            ? DraftFormat.Embed
            : DraftFormat.Plain));

    /// <summary>The "must have one of these roles" menu.</summary>
    public static Eff<RT, Answer> Allow(Interaction interaction, ModeratorCall call) =>
        Changing(interaction, call, new DraftChange.Allow(RolesOf(interaction)));

    /// <summary>The "must not have any of these roles" menu.</summary>
    public static Eff<RT, Answer> Deny(Interaction interaction, ModeratorCall call) =>
        Changing(interaction, call, new DraftChange.Deny(RolesOf(interaction)));

    /// <summary>Cancel, on the editor or the version picker: the session dropped, the message closed.</summary>
    public static Eff<RT, Answer> Cancel(Interaction interaction, ModeratorCall call) =>
        CommandDrafts<RT>.Get(call.Guild, interaction.Invocation.User, TokenOf(interaction), call.At)
            .Bind(found => found.Match(
                session => CommandDrafts<RT>.Drop(session).Map(_ => Close(session is EditorSession.Browsing
                    ? "Nothing was restored."
                    : "Nothing was saved.")),
                () => Eff<RT, Answer>.Pure(Close("Nothing was saved."))));

    /// <summary>The moderator's open draft that <paramref name="interaction" />'s token names, if any.</summary>
    public static Eff<RT, Option<CommandDraft>> DraftOf(Interaction interaction, ModeratorCall call) =>
        CommandDrafts<RT>.Get(call.Guild, interaction.Invocation.User, TokenOf(interaction), call.At)
            .Map(found => found.Bind(session => session is EditorSession.Editing(var draft)
                ? Some(draft)
                : None));

    public static DraftToken TokenOf(Interaction interaction) => new(interaction.Id.Token);

    public static Answer Close(string text) => new Answer.Update(EditorView.Closed(text));

    private static Eff<RT, Answer> Changing(Interaction interaction, ModeratorCall call, DraftChange change) =>
        DraftOf(interaction, call).Bind(found => found.Match(
            draft => Change(draft, change, call),
            () => Eff<RT, Answer>.Pure(Close(Expired))));

    private static Eff<RT, Answer> Change(CommandDraft draft, DraftChange change, ModeratorCall call) =>
        Redraw(draft.Apply(change, call.At), call);

    /// <summary>Keeps <paramref name="draft" /> and redraws the editor with it.</summary>
    public static Eff<RT, Answer> Redraw(CommandDraft draft, ModeratorCall call) =>
        CommandDrafts<RT>.Put(new EditorSession.Editing(draft), call.At)
            .Map(Answer (_) => new Answer.Update(EditorView.Of(draft)));

    /// <summary>A role menu's values: role ids. A value that isn't one is left out.</summary>
    private static Seq<RoleId> RolesOf(Interaction interaction) =>
        interaction.Values.Choose(value => ulong.TryParse(value, out var id) ? Some(new RoleId(id)) : None);
}
