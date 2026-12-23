// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Editors;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>
///     A menu choice as one settings write, then the editor redrawn in place, with a moderation log line when anything
///     changed.
/// </summary>
public static class ApplyListChange<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>Adds or removes the picked members and roles, and redraws.</summary>
    public static Eff<RT, Answer> Run<TDoc>(
        ListEditorSet<TDoc> set,
        ListChange change,
        Seq<ListTarget> picked,
        int page,
        ModeratorCall call
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        from write in Settings<RT>.Update<TDoc, Seq<ListTarget>>(call, document =>
            Fin.Succ(
                change is ListChange.Add ? set.Add(document, picked) : set.Remove(document, picked)
            )
        )
        from document in Settings<RT>.Read<TDoc>(call.Guild)
        let changed = write.Match(targets => targets, () => Seq<ListTarget>())
        from _ in SettingsEditorTelemetry<RT>.Changed(
            set.Editor,
            Action(change),
            picked.Count,
            changed.Count
        )
        select ApplyListChange.Redrawn(
            set,
            change,
            picked,
            changed,
            set.Items(document),
            page,
            call
        );

    private static string Action(ListChange change) =>
        change is ListChange.Add ? ListEditorIds.Add : ListEditorIds.Remove;
}

public static class ApplyListChange
{
    public const string Everyone = "@everyone can't be on the list.";

    /// <summary>
    ///     A mentionable menu's picks: a role when the interaction resolved it as one, else a member. @everyone (the
    ///     guild's own id) is left out, as is anything that isn't an id.
    /// </summary>
    [Pure]
    public static Seq<ListTarget> Picked(Interaction interaction, GuildId guild) =>
        interaction
            .Values.Choose(value =>
                ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    ? Some(id)
                    : None
            )
            .Filter(id => id != guild.Value)
            .Map(
                ListTarget (id) =>
                    interaction.ResolvedRoles.Contains(id)
                        ? new ListTarget.Role(new RoleId(id))
                        : new ListTarget.Member(new UserId(id))
            )
            .Distinct();

    /// <summary>"@Mara added @a, @b to the XP ignore list." or "@Mara removed @a from the XP ignore list."</summary>
    [Pure]
    public static GuildLogMessage Log<TDoc>(
        ListEditorSet<TDoc> set,
        ListChange change,
        Seq<ListTarget> changed,
        ModeratorCall call
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        GuildLogMessage.Text(
            call.Guild,
            GuildLogType.Moderation,
            call.At,
            $"{MentionText.Of(call.Acting.Moderator)} "
                + (
                    change is ListChange.Add
                        ? $"added {AllOf(changed)} to {set.Noun}."
                        : $"removed {AllOf(changed)} from {set.Noun}."
                ),
            GrimoireColor.Purple
        );

    /// <summary>The editor redrawn with the status, logged when something changed.</summary>
    [Pure]
    public static Answer Redrawn<TDoc>(
        ListEditorSet<TDoc> set,
        ListChange change,
        Seq<ListTarget> picked,
        Seq<ListTarget> changed,
        Seq<ListTarget> items,
        int page,
        ModeratorCall call
    )
        where TDoc : class, ISettingsDocument<TDoc>
    {
        Answer answer = new Answer.Update(
            ListEditorView.Of(set, items, page, Status(change, picked, changed), call.At)
        );
        return changed.IsEmpty ? answer : answer.Logged(Log(set, change, changed, call));
    }

    /// <summary>"Added @a, @b." and "@c was already on the list."; "Removed @a." and "@b wasn't on the list."</summary>
    [Pure]
    public static string Status(ListChange change, Seq<ListTarget> picked, Seq<ListTarget> changed)
    {
        var changedSet = toHashSet(changed);
        var unchanged = picked.Filter(target => !changedSet.Contains(target));
        var lines = picked.IsEmpty
            ? Seq(Everyone)
            : Seq(
                changed.IsEmpty
                    ? string.Empty
                    : $"{(change is ListChange.Add ? "Added" : "Removed")} {List(changed)}.",
                unchanged.IsEmpty
                    ? string.Empty
                    : $"{List(unchanged)} {(unchanged.Count == 1 ? "was" : "were")}"
                        + (change is ListChange.Add ? " already on the list." : "n't on the list.")
            );
        return string.Join('\n', lines.Filter(line => line.Length > 0));
    }

    private static string AllOf(Seq<ListTarget> targets) =>
        string.Join(", ", targets.Map(target => target.Mention));

    private static string List(Seq<ListTarget> targets) =>
        string.Join(", ", targets.Take(Named).Map(target => target.Mention))
        + (targets.Count > Named ? $" and {targets.Count - Named} more" : string.Empty);

    /// <summary>At most this many members and roles are named in the status, then "and N more".</summary>
    public const int Named = 5;
}
