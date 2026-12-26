// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>Who can make a fix, and its wording. Pure.</summary>
public static class Remedies
{
    /// <summary>
    ///     A fix the bot would make by editing the overwrites of <paramref name="edited" />: the channel alone, or a
    ///     category and every channel synced with it, category first. If the bot can see each of them, has Connect in
    ///     each voice and stage channel, and has Manage Roles in each, <c>/Diagnostics Fix</c> can do it, for the bits
    ///     it may write there. Otherwise the moderators must grant the first of those it lacks, in the first place it
    ///     lacks it.
    /// </summary>
    [Pure]
    public static Remedy ForBot(Seq<(ChannelSnapshot Channel, DiscordPermissions BotIn)> edited) =>
        edited.Choose(Lacks).Head.Match(lacking => lacking, () => new Remedy.Automatic().As());

    [Pure]
    private static Option<Remedy> Lacks(
        (ChannelSnapshot Channel, DiscordPermissions BotIn) edited
    ) =>
        Needed(edited.Channel.Type)
            .Find(permission => !edited.BotIn.HasPermission(permission))
            .Map(permission => new Remedy.GrantIn(edited.Channel.Id, [permission]).As());

    [Pure]
    private static Seq<DiscordPermission> Needed(DiscordChannelType type) =>
        type is DiscordChannelType.Voice or DiscordChannelType.Stage
            ?
            [
                DiscordPermission.ViewChannel,
                DiscordPermission.Connect,
                DiscordPermission.ManageRoles,
            ]
            : [DiscordPermission.ViewChannel, DiscordPermission.ManageRoles];

    /// <summary>
    ///     What resolves a finding in <paramref name="subject" />, from "run /Diagnostics Fix." to what to grant or
    ///     remove by hand. Without a subject, every channel is named.
    /// </summary>
    [Pure]
    public static string Text(
        Remedy remedy,
        Option<ChannelSnapshot> subject,
        TextStyle style,
        LeakOf leak = LeakOf.Roles
    )
    {
        bool IsSubject(ChannelId where) => subject.Exists(channel => channel.Id == where);
        string Place(ChannelId where) => IsSubject(where) ? "this channel" : style.Channel(where);

        string Synced(ChannelId where) =>
            subject
                .Filter(channel => channel.Id != where)
                .Match(
                    channel =>
                        channel.Parent == Some(where)
                            ? " This channel is synced with it."
                            : " It's synced with this channel's category, so I'd change it too.",
                    () => string.Empty
                );

        return remedy switch
        {
            Remedy.Automatic => $"run {style.Code("/Diagnostics Fix")}.",
            Remedy.GrantIn(var where, var permissions) =>
                $"{ManualSteps.Grant(Place(where), permissions, style)}.{Synced(where)}",
            Remedy.GrantInServer(var where, var permission) =>
                $"{ManualSteps.InServer([permission], style)}, which covers every channel; or "
                    + $"{ManualSteps.Grant(Place(where), [DiscordPermission.ManageRoles], style)}.{Synced(where)}",
            Remedy.AllowOrIgnore(var where) => leak is LeakOf.Members
                ? $"{ManualSteps.Clear(Place(where), "each member named", style)}. If they should keep posting, "
                    + $"ignore them instead with {style.Code("/Diagnostics Ignore")}.{Synced(where)}"
                : $"{ManualSteps.Clear(Place(where), "each role named", style)}. If a role should keep posting, "
                    + $"ignore it instead with {style.Code("/Diagnostics Ignore")}.{Synced(where)}",
            Remedy.ChooseAnotherChannel(var setting) =>
                $"choose another channel with {style.Code(CommandFor(setting))}, or turn the setting off.",
            Remedy.MoveBotAbove(var role) =>
                $"{ManualSteps.RoleOrder(style.Bold(style.RoleById(role)), style)}.",
            Remedy.RemoveReward(_) => $"remove the reward with {style.Code("/Rewards Remove")}.",
        };
    }

    /// <summary>"**Embed Links**", "**Embed Links** and **Attach Files**", "**A**, **B** and **C**".</summary>
    [Pure]
    public static string Names(Seq<DiscordPermission> permissions, TextStyle style) =>
        And(permissions.Map(permission => style.Bold(PermissionNames.Of(permission))));

    /// <summary>"a", "a and b", "a, b and c".</summary>
    [Pure]
    public static string And(Seq<string> items) =>
        items.Count <= 1
            ? string.Concat(items)
            : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];

    /// <summary>The command that sets a channel setting.</summary>
    [Pure]
    public static string CommandFor(SettingReference setting) =>
        setting switch
        {
            SettingReference.Log(var type, _) => LogNames.CommandFor(type),
            SettingReference.UserCommandChannel => LogNames.UserCommandChannelCommand,
            SettingReference.Reward or SettingReference.Entry => throw new UnreachableException(
                $"A {setting.GetType().Name} isn't a channel setting."
            ),
        };
}

/// <summary>What resolves a finding. The wording is the renderer's.</summary>
public closed record Remedy
{
    /// <summary><c>/Diagnostics Fix</c> can do it.</summary>
    public sealed record Automatic : Remedy;

    /// <summary>
    ///     The bot's role needs <paramref name="Permissions" /> in <paramref name="Where" />: granted there, or a deny
    ///     there removed. <paramref name="Where" /> is the category for a channel synced with it, and a thread's parent.
    /// </summary>
    public sealed record GrantIn(ChannelId Where, Seq<DiscordPermission> Permissions) : Remedy;

    /// <summary>
    ///     The bot's role needs <paramref name="Permission" /> in the server, which covers every channel; or Manage
    ///     Permissions in <paramref name="Where" />, which lets it write any bit there. <paramref name="Where" /> is the
    ///     category for a channel synced with it.
    /// </summary>
    public sealed record GrantInServer(ChannelId Where, DiscordPermission Permission) : Remedy;

    /// <summary>
    ///     A role's or member's allow overwrite in <paramref name="Where" />: remove it, or ignore them if it's
    ///     intended. Never automatic.
    /// </summary>
    public sealed record AllowOrIgnore(ChannelId Where) : Remedy;

    /// <summary>Choose another channel with the command that sets it, or turn the setting off.</summary>
    public sealed record ChooseAnotherChannel(SettingReference Setting) : Remedy;

    /// <summary>Drag the bot's role above <paramref name="Role" /> in Server Settings > Roles.</summary>
    public sealed record MoveBotAbove(RoleId Role) : Remedy;

    /// <summary>Remove the reward with <c>/Rewards Remove</c>: nobody can give a managed role.</summary>
    public sealed record RemoveReward(RoleId Role) : Remedy;

    /// <summary>This case as a <see cref="Remedy" />.</summary>
    public Remedy As() => this;
}

/// <summary>Which kind of overwrite a leak is, for the wording of its fix.</summary>
public enum LeakOf
{
    Roles,
    Members,
}

/// <summary>How the report names things: Discord markdown and mentions, or plain text with names.</summary>
public sealed record TextStyle(
    Func<string, string> Heading,
    Func<string, string> Bold,
    Func<string, string> Italic,
    Func<string, string> Code,
    Func<ChannelId, string> Channel,
    Func<RoleSnapshot, string> Role,
    Func<UserId, string> Member,
    Func<RoleId, string> RoleById
)
{
    /// <summary>The bot's role as a step names it: "**Grimoire** (my role)", or "my role" when it isn't known.</summary>
    public string MyRole { get; init; } = "my role";

    /// <summary>This style, naming the bot's role as <paramref name="botRole" />.</summary>
    [Pure]
    public TextStyle Naming(Option<RoleSnapshot> botRole) =>
        this with
        {
            MyRole = botRole.Match(
                role => $"{this.Bold(this.Role(role))} (my role)",
                () => "my role"
            ),
        };

    /// <summary>The bot's own managed role in <paramref name="layout" />.</summary>
    [Pure]
    public static Option<RoleSnapshot> BotRoleOf(GuildLayout layout) =>
        layout.Roles.Find(role => role.IsBotRole && layout.Bot.Roles.Exists(id => id == role.Id));

    /// <summary>For an embed or a reply in <paramref name="layout" />, naming the bot's role.</summary>
    [Pure]
    public static TextStyle MarkdownIn(GuildLayout layout) => Markdown.Naming(BotRoleOf(layout));

    /// <summary>For an embed or a reply: bold, italics, code and mentions.</summary>
    public static TextStyle Markdown { get; } =
        new(
            text => $"### {text}",
            text => $"**{text}**",
            text => $"*{text}*",
            text => $"`{text}`",
            channel => $"<#{channel.Value}>",
            role => $"<@&{role.Id.Value}>",
            member => $"<@{member.Value}>",
            role => $"<@&{role.Value}>"
        );

    /// <summary>For the attached Markdown file, naming no member but the bot.</summary>
    [Pure]
    public static TextStyle File(GuildLayout layout) => File(layout, []);

    /// <summary>
    ///     For the attached Markdown file: the same Markdown, with names instead of mentions, escaped; the bot as
    ///     "Name (me)", a member by their name in <paramref name="names" />, or else by id.
    /// </summary>
    [Pure]
    public static TextStyle File(GuildLayout layout, HashMap<UserId, string> names) =>
        new TextStyle(
            text => $"## {text}",
            text => $"**{text}**",
            text => $"*{text}*",
            text => $"`{text}`",
            channel =>
                "#"
                + MarkdownText.Escape(
                    layout
                        .Channel(channel)
                        .Map(found => found.Channel.Name)
                        .IfNone(channel.Value.ToString())
                ),
            role => MarkdownText.Escape(role.Name),
            member =>
                member == layout.Bot.User.Id
                    ? $"{MarkdownText.Escape(layout.Bot.DisplayName)} (me)"
                    : names.Find(member).IfNone(() => member.Value.ToString()),
            role =>
                layout
                    .Roles.Find(found => found.Id == role)
                    .Map(found => MarkdownText.Escape(found.Name))
                    .IfNone(() => role.Value.ToString())
        ).Naming(BotRoleOf(layout));
}
