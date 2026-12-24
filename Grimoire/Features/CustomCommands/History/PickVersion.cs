// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.History;

/// <summary>
///     The version picker's menu and buttons: pick a version to preview, page the menu, restore the picked version as
///     the newest, or carry it into the editor. A picker that expired or was replaced closes the message instead.
/// </summary>
public static class PickVersion<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ICommandCatalogIO>,
        Has<Eff<RT>, ICommandDraftsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>A version picked in the menu: read whole and previewed. A value not on the page is not found.</summary>
    public static Eff<RT, Answer> Pick(Interaction interaction, ModeratorCall call) =>
        Picking(interaction, call, pick =>
            interaction
                .Values.Head.Bind(CustomCommandVersion.Parse)
                .Bind(pick.Page.Find)
                .Match(entry => Picked(call, pick, entry), () => Gone(pick))
        );

    /// <summary>The listed version read whole and kept as the picked one; gone when it was forgotten meanwhile.</summary>
    private static Eff<RT, Answer> Picked(
        ModeratorCall call,
        VersionPick pick,
        VersionEntry entry
    ) =>
        Versions<RT>
            .Find(call.Guild, pick.Name, entry)
            .Bind(found =>
                found.Match(
                    version => Keep(pick.WithPicked(version, call.At), call),
                    () => Gone(pick)
                )
            );

    private static Eff<RT, Answer> Picking(
        Interaction interaction,
        ModeratorCall call,
        Func<VersionPick, Eff<RT, Answer>> act
    ) =>
        CommandDrafts<RT>
            .Get(
                call.Guild,
                interaction.Invocation.User,
                SessionAnswers<RT>.TokenOf(interaction),
                call.At
            )
            .Bind(found =>
                found
                    .Bind(session =>
                        session is EditorSession.Browsing(var pick) ? Some(pick) : None
                    )
                    .Match(act, () => Eff<RT, Answer>.Pure(SessionAnswers<RT>.Close(Expired)))
            );

    public const string Expired = "This version picker expired. Run /Commands History again.";
    public const string AlreadyCurrent = "That's already the current version.";

    private static Eff<RT, Answer> Keep(VersionPick pick, ModeratorCall call) =>
        CommandDrafts<RT>
            .Put(new EditorSession.Browsing(pick), call.At)
            .Map(_ => new Answer.Update(VersionPicker.Of(pick)).As());

    /// <summary>The picked version isn't there: forgotten meanwhile, or a value no menu holds. The picker closes.</summary>
    private static Eff<RT, Answer> Gone(VersionPick pick) =>
        CommandDrafts<RT>
            .Drop(new EditorSession.Browsing(pick))
            .Map(_ => SessionAnswers<RT>.Close(Versions<RT>.NotFound(pick.Name).Message));

    /// <summary>The menu's "Older versions…" or "Newer versions…": the next page loaded into it.</summary>
    public static Eff<RT, Answer> Page(Interaction interaction, ModeratorCall call) =>
        Picking(interaction, call, pick =>
            Versions<RT>
                .Page(
                    call.Guild,
                    pick.Name,
                    Some(
                        interaction.Values.Head.Exists(value => value == EditorIds.Older)
                            ? pick.Page.OlderFrom
                            : pick.Page.NewerFrom
                    )
                )
                .Bind(page =>
                    page.Entries.IsEmpty ? Gone(pick) : Keep(pick.WithPage(page, call.At), call)
                )
        );

    public static Eff<RT, Answer> Restore(Interaction interaction, ModeratorCall call) =>
        Picking(interaction, call, pick => Restoring(pick, call, false));

    /// <summary>The picked version written as the newest, by this moderator now; never a copy of the current one.</summary>
    private static Eff<RT, Answer> Restoring(VersionPick pick, ModeratorCall call, bool force) =>
        pick.PickedIsCurrent && !force
            ? Eff<RT, Answer>.Pure(SessionAnswers<RT>.Close(AlreadyCurrent))
            : Write(
                pick,
                pick.Picked.Command with
                {
                    Author = call.Acting.Actor,
                    CreatedAt = call.At,
                },
                call,
                force
            );

    private static Eff<RT, Answer> Write(
        VersionPick pick,
        LearnedCommand restored,
        ModeratorCall call,
        bool force
    ) =>
        Db<RT>
            .WriteReturning<CustomCommandSql.Saving>(
                CustomCommandSql.Save(
                    call.Guild,
                    restored,
                    force ? SaveBasis.Anything : new SaveBasis.Newest(Some(pick.OpenedAt))
                )
            )
            .Bind(saving =>
                saving.Saved ? Restored(pick, restored, call, force) : Refused(pick, saving, call)
            );

    private static Eff<RT, Answer> Restored(
        VersionPick pick,
        LearnedCommand restored,
        ModeratorCall call,
        bool force
    ) =>
        from _ in CommandCatalog<RT>.Forget(call.Guild)
        from __ in CommandDrafts<RT>.Drop(new EditorSession.Browsing(pick))
        from ___ in CustomCommandTelemetry<RT>.Saved(
            force ? CommandSave.Forced : CommandSave.Restored
        )
        select new Answer.Update(VersionPicker.Restored(pick, restored)).Logged(
            PickVersion.Restored(call, pick.Name, pick.Picked.Command.CreatedAt)
        );

    private static Eff<RT, Answer> Refused(
        VersionPick pick,
        CustomCommandSql.Saving saving,
        ModeratorCall call
    ) =>
        from _ in CustomCommandTelemetry<RT>.Saved(CommandSave.Changed)
        from answer in Keep(
            pick.WithConflict(new SaveConflict(Optional(saving.Newest)), call.At),
            call
        )
        select answer;

    public static Eff<RT, Answer> RestoreAnyway(Interaction interaction, ModeratorCall call) =>
        Picking(interaction, call, pick => Restoring(pick, call, true));

    /// <summary>Edit this version: the picker becomes an editor draft of the picked version, with the same token.</summary>
    public static Eff<RT, Answer> Edit(Interaction interaction, ModeratorCall call) =>
        Picking(interaction, call, pick =>
            from current in CommandCatalog<RT>.Find(call.Guild, pick.Name)
            from roles in ExistingRoles<RT>.Of(call.Guild, Some(pick.Picked.Command.Access))
            from answer in SessionAnswers<RT>.Redraw(
                CommandDraft.From(pick, current, roles, call.At),
                call
            )
            select answer
        );
}

public static class PickVersion
{
    /// <summary>The mod-log line for a restore from the version picker.</summary>
    [Pure]
    public static GuildLogMessage Restored(
        ModeratorCall call,
        CustomCommandName name,
        DateTimeOffset version
    ) =>
        GuildLogMessage.Text(
            call.Guild,
            GuildLogType.Moderation,
            call.At,
            $"{MentionText.Of(call.Acting.Moderator)} reverted command `{name}` to the version from "
                + $"<t:{version.ToUnixTimeSeconds()}:f>.",
            GrimoireColor.Purple
        );
}
