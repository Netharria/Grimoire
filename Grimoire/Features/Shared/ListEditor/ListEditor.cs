// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>
///     The list editor's effects: drawn from the document (a cache read), and a menu choice as one settings write,
///     then the editor redrawn in place, with a moderation log line when anything changed.
/// </summary>
public static class ListEditor<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>A slash command's opening: the editor on its first page.</summary>
    public static Eff<RT, Opening> Run<TDoc>(ListEditorSet<TDoc> set, ModeratorCall call)
        where TDoc : class, ISettingsDocument<TDoc> =>
        View(set, call, 0, string.Empty).Map(Opening (view) => new Opening.Message(view));

    /// <summary>The editor on <paramref name="page" />, with <paramref name="status" /> under the list.</summary>
    public static Eff<RT, DiscordInteractionResponseBuilder> View<TDoc>(ListEditorSet<TDoc> set, ModeratorCall call,
        int page, string status) where TDoc : class, ISettingsDocument<TDoc> =>
        Settings<RT>.Read<TDoc>(call.Guild)
            .Map(document => ListEditorView.Of(set, set.Items(document), page, status, call.At));

    /// <summary>Adds or removes the picked members and roles, and redraws.</summary>
    public static Eff<RT, Answer> Apply<TDoc>(ListEditorSet<TDoc> set, ListChange change, Seq<ListTarget> picked,
        int page, ModeratorCall call) where TDoc : class, ISettingsDocument<TDoc> =>
        from write in Settings<RT>.Update<TDoc, Seq<ListTarget>>(call,
            document => Fin.Succ(change is ListChange.Add ? set.Add(document, picked) : set.Remove(document, picked)))
        from document in Settings<RT>.Read<TDoc>(call.Guild)
        let changed = write.Match(targets => targets, () => Seq<ListTarget>())
        from _ in SettingsEditorTelemetry<RT>.Changed(set.Editor, Action(change), picked.Count, changed.Count)
        select ListEditor.Redrawn(set, change, picked, changed, set.Items(document), page, call);

    private static string Action(ListChange change) =>
        change is ListChange.Add ? ListEditorIds.Add : ListEditorIds.Remove;
}

public static class ListEditor
{
    /// <summary>At most this many members and roles are named in the status, then "and N more".</summary>
    public const int Named = 5;

    public const string Everyone = "@everyone can't be on the list.";

    /// <summary>
    ///     A mentionable menu's picks: a role when the interaction resolved it as one, else a member. @everyone (the
    ///     guild's own id) is left out, as is anything that isn't an id.
    /// </summary>
    [Pure]
    public static Seq<ListTarget> Picked(Interaction interaction, GuildId guild) =>
        interaction.Values
            .Choose(value => ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? Some(id)
                : None)
            .Filter(id => id != guild.Value)
            .Map(ListTarget (id) => interaction.ResolvedRoles.Contains(id)
                ? new ListTarget.Role(new RoleId(id))
                : new ListTarget.Member(new UserId(id)))
            .Distinct();

    /// <summary>The editor redrawn with the status, logged when something changed.</summary>
    [Pure]
    public static Answer Redrawn<TDoc>(ListEditorSet<TDoc> set, ListChange change, Seq<ListTarget> picked,
        Seq<ListTarget> changed, Seq<ListTarget> items, int page, ModeratorCall call)
        where TDoc : class, ISettingsDocument<TDoc>
    {
        Answer answer = new Answer.Update(ListEditorView.Of(set, items, page, Status(change, picked, changed), call.At));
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
            : Seq(changed.IsEmpty ? string.Empty : $"{(change is ListChange.Add ? "Added" : "Removed")} {List(changed)}.",
                unchanged.IsEmpty
                    ? string.Empty
                    : $"{List(unchanged)} {(unchanged.Count == 1 ? "was" : "were")}"
                      + (change is ListChange.Add ? " already on the list." : "n't on the list."));
        return string.Join('\n', lines.Filter(line => line.Length > 0));
    }

    /// <summary>"@Mara added @a, @b to the XP ignore list." or "@Mara removed @a from the XP ignore list."</summary>
    [Pure]
    public static GuildLogMessage Log<TDoc>(ListEditorSet<TDoc> set, ListChange change, Seq<ListTarget> changed,
        ModeratorCall call) where TDoc : class, ISettingsDocument<TDoc> =>
        GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            $"{MentionText.Of(call.Acting.Moderator)} "
            + (change is ListChange.Add
                ? $"added {AllOf(changed)} to {set.Noun}."
                : $"removed {AllOf(changed)} from {set.Noun}."),
            GrimoireColor.Purple);

    private static string List(Seq<ListTarget> targets) =>
        string.Join(", ", targets.Take(Named).Map(target => target.Mention))
        + (targets.Count > Named ? $" and {targets.Count - Named} more" : string.Empty);

    private static string AllOf(Seq<ListTarget> targets) => string.Join(", ", targets.Map(target => target.Mention));
}

/// <summary>
///     The list editor's routes for one list: <c>open</c> (the launcher's button, a new private editor), <c>page</c>,
///     <c>add</c> and <c>remove</c>. Each carries the list's module and permission.
/// </summary>
public static class ListEditorRoutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The route for <paramref name="id" /> when it's one of <paramref name="set" />'s. Pure.</summary>
    [Pure]
    public static Option<InteractionRoute<RT>> Of<TDoc>(ListEditorSet<TDoc> set, InteractionId id)
        where TDoc : class, ISettingsDocument<TDoc> =>
        id.Feature != set.Feature
            ? None
            : from page in ChannelRuleIds.PageOf(id)
            from act in Act(set, id.Action, page)
            select new InteractionRoute<RT>($"{set.Editor}.{id.Action}", set.Module, set.Permission, act);

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Act<TDoc>(ListEditorSet<TDoc> set,
        string action, int page) where TDoc : class, ISettingsDocument<TDoc> =>
        action switch
        {
            ChannelRuleIds.Open => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>((_, call) =>
                ListEditor<RT>.View(set, call, 0, string.Empty).Map(Answer (view) => new Answer.Private(view))),
            ChannelRuleIds.Page => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>((_, call) =>
                ListEditor<RT>.View(set, call, page, string.Empty)
                    .Map(Answer (view) => new Answer.Update(view))),
            ListEditorIds.Add => Change(set, ListChange.Add, page),
            ListEditorIds.Remove => Change(set, ListChange.Remove, page),
            _ => None
        };

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Change<TDoc>(ListEditorSet<TDoc> set,
        ListChange change, int page) where TDoc : class, ISettingsDocument<TDoc> =>
        Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>((interaction, call) =>
            ListEditor<RT>.Apply(set, change, ListEditor.Picked(interaction, call.Guild), page, call));
}
