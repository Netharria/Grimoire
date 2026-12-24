// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>Whether each configured channel and role is one the bot can use as set up. Pure.</summary>
public static class SettingsDiagnostics
{
    /// <summary>
    ///     Each reference checked: a log's channel against <c>LogChannelRules</c>, the user command channel for
    ///     existing, each reward's role for being giveable, each entry for naming something that exists. A log
    ///     finding is <c>Automatic</c> when <paramref name="afterFix" />, the layout as Fix's plan would leave it,
    ///     gives the bot everything it needs there. Leveling's setup problem comes first and replaces the rank
    ///     findings.
    /// </summary>
    [Pure]
    public static SettingsResult Check(
        GuildLayout now,
        GuildLayout afterFix,
        Seq<SettingReference> references,
        HashMap<ChannelId, ChannelLookup> lookups
    )
    {
        var giveable = references
            .Choose(reference =>
                reference is SettingReference.Reward reward
                    ? now.Roles.Find(role => role.Id == reward.Role)
                    : None
            )
            .Filter(role => !role.IsManaged);
        var noManageRoles =
            !giveable.IsEmpty
            && !now.Bot.Permissions.HasPermission(DiscordPermission.Administrator)
            && !now.Bot.Permissions.HasPermission(DiscordPermission.ManageRoles);
        var checks = references.Map(reference =>
            One(now, afterFix, reference, lookups, noManageRoles)
        );
        return new SettingsResult(
            noManageRoles ? [SettingsSetupFinding.LevelingBotMissingManageRoles] : [],
            checks.Bind(check => check.Finding.ToSeq()),
            checks.Filter(check => check.Leftover).Map(check => check.Reference)
        );
    }

    /// <summary>The channel as the layout holds it, or as the lookup found it; None for one gone or hidden.</summary>
    [Pure]
    public static Option<ChannelSnapshot> Resolve(
        GuildLayout layout,
        ChannelId channel,
        HashMap<ChannelId, ChannelLookup> lookups
    ) =>
        layout.Channel(channel).Map(found => found.Channel)
        | lookups
            .Find(channel)
            .Bind(lookup =>
                lookup is ChannelLookup.Found(var found)
                    ? Some(found)
                    : Option<ChannelSnapshot>.None
            );

    [Pure]
    private static (SettingReference Reference, Option<SettingFinding> Finding, bool Leftover) One(
        GuildLayout now,
        GuildLayout afterFix,
        SettingReference reference,
        HashMap<ChannelId, ChannelLookup> lookups,
        bool noManageRoles
    ) =>
        reference switch
        {
            SettingReference.Log log => (reference, Log(now, afterFix, log, lookups), false),
            SettingReference.UserCommandChannel setting => (
                reference,
                IsGone(now, setting.Channel, lookups)
                    ? Some<SettingFinding>(new SettingFinding.UserCommandChannelGone(setting))
                    : None,
                false
            ),
            SettingReference.Reward reward => now
                .Roles.Find(role => role.Id == reward.Role)
                .Match(
                    role => (reference, Reward(now, reward, role, noManageRoles), false),
                    () => (reference, Option<SettingFinding>.None, true)
                ),
            SettingReference.Entry(_, EntryTarget.Channel(var channel)) => (
                reference,
                None,
                IsGone(now, channel, lookups)
            ),
            SettingReference.Entry(_, EntryTarget.Role(var role)) => (
                reference,
                None,
                now.Roles.Find(held => held.Id == role).IsNone
            ),
        };

    /// <summary>
    ///     Where the bot's permissions in a channel are set: a thread's parent, the category of a channel synced with
    ///     it, or the channel.
    /// </summary>
    [Pure]
    public static ChannelId Where(GuildLayout layout, ChannelSnapshot channel)
    {
        var at = LogChannelRules.IsThread(channel.Type)
            ? channel.Parent.IfNone(channel.Id)
            : channel.Id;
        return layout
            .Channel(at)
            .Bind(found => layout.FixedTogether(found).Head)
            .Map(head => head.Channel.Id)
            .IfNone(at);
    }

    /// <summary>Whether a channel the layout doesn't hold was deleted.</summary>
    [Pure]
    public static bool IsGone(
        GuildLayout layout,
        ChannelId channel,
        HashMap<ChannelId, ChannelLookup> lookups
    ) =>
        layout.Channel(channel).IsNone
        && lookups.Find(channel).Exists(lookup => lookup is ChannelLookup.Gone);

    [Pure]
    private static Option<SettingFinding> Log(
        GuildLayout now,
        GuildLayout afterFix,
        SettingReference.Log log,
        HashMap<ChannelId, ChannelLookup> lookups
    )
    {
        if (IsGone(now, log.Channel, lookups))
            return new SettingFinding.LogChannelGone(log);

        return Resolve(now, log.Channel, lookups)
            .Match(
                channel =>
                {
                    if (!LogChannelRules.HoldsMessages(channel.Type))
                        return Some<SettingFinding>(
                            new SettingFinding.LogChannelCannotHoldMessages(log, channel)
                        );

                    var needs = LogChannelRules.Needs(log.Type, channel.Type);
                    var missing = LogChannelRules.Lacks(now, channel, needs);
                    if (missing.IsEmpty)
                        return None;

                    var remedy = LogChannelRules.Lacks(afterFix, channel, needs).IsEmpty
                        ? new Remedy.Automatic().As()
                        : new Remedy.GrantIn(Where(now, channel), missing).As();
                    return new SettingFinding.LogChannelCannotPost(log, channel, missing, remedy);
                },
                () =>
                {
                    var hidden = new ChannelSnapshot(
                        log.Channel,
                        Some(now.Guild),
                        string.Empty,
                        DiscordChannelType.Text,
                        None
                    );
                    return Some<SettingFinding>(
                        new SettingFinding.LogChannelCannotPost(
                            log,
                            hidden,
                            [DiscordPermission.ViewChannel],
                            new Remedy.GrantIn(log.Channel, [DiscordPermission.ViewChannel])
                        )
                    );
                }
            );
    }

    [Pure]
    private static Option<SettingFinding> Reward(
        GuildLayout layout,
        SettingReference.Reward reward,
        RoleSnapshot role,
        bool noManageRoles
    ) =>
        role.IsManaged ? new SettingFinding.RewardRoleManaged(reward, role)
        : !noManageRoles && !BotRank.CanGive(layout.Bot, role)
            ? new SettingFinding.RewardRoleAboveBot(reward, role)
        : None;
}

/// <summary>What the settings check found: setup problems, findings, and settings naming deleted things.</summary>
/// <param name="Leftovers">Entries and rewards naming a channel or role that no longer exists. They do nothing.</param>
public sealed record SettingsResult(
    Seq<SettingsSetupFinding> Setup,
    Seq<SettingFinding> Findings,
    Seq<SettingReference> Leftovers
)
{
    public static SettingsResult Empty { get; } = new([], [], []);

    /// <summary>Every problem: the setup problems and the findings. Leftovers aren't problems.</summary>
    public int Problems => this.Setup.Count + this.Findings.Count;

    /// <summary>The findings <c>/Diagnostics Fix</c> resolves.</summary>
    public int Automatic => this.Findings.Count(finding => finding.Remedy is Remedy.Automatic);

    /// <summary>One module's part.</summary>
    [Pure]
    public SettingsResult For(Module module) =>
        new(
            this.Setup.Filter(finding => ModuleOf(finding) == module),
            this.Findings.Filter(finding => finding.Reference.Module == module),
            this.Leftovers.Filter(reference => reference.Module == module)
        );

    [Pure]
    public static Module ModuleOf(SettingsSetupFinding finding) =>
        finding switch
        {
            SettingsSetupFinding.LevelingBotMissingManageRoles => Module.Leveling,
            _ => throw new UnreachableException($"Unhandled setup finding {finding}."),
        };
}

/// <summary>A setup problem of a module's settings as a whole.</summary>
public enum SettingsSetupFinding
{
    /// <summary>The bot lacks Manage Roles, and there's a reward it could otherwise give.</summary>
    LevelingBotMissingManageRoles,
}

/// <summary>A setting that names a channel or role the bot can't use as set up, and what resolves it.</summary>
public closed record SettingFinding
{
    private SettingFinding(SettingReference reference, Remedy remedy)
    {
        this.Reference = reference;
        this.Remedy = remedy;
    }

    public SettingReference Reference { get; }
    public Remedy Remedy { get; }

    /// <summary>The finding's kind, as the counter names it.</summary>
    public SettingFindingKind Kind =>
        this switch
        {
            LogChannelGone => SettingFindingKind.LogChannelGone,
            LogChannelCannotHoldMessages => SettingFindingKind.LogChannelCannotHoldMessages,
            LogChannelCannotPost => SettingFindingKind.LogChannelCannotPost,
            UserCommandChannelGone => SettingFindingKind.UserCommandChannelGone,
            RewardRoleManaged => SettingFindingKind.RewardRoleManaged,
            RewardRoleAboveBot => SettingFindingKind.RewardRoleAboveBot,
        };

    /// <summary>The log's channel was deleted.</summary>
    public sealed record LogChannelGone(SettingReference.Log Log)
        : SettingFinding(Log, new Remedy.ChooseAnotherChannel(Log));

    /// <summary>The log's channel is a category, forum, media or directory channel, which holds no messages.</summary>
    public sealed record LogChannelCannotHoldMessages(
        SettingReference.Log Log,
        ChannelSnapshot Channel
    ) : SettingFinding(Log, new Remedy.ChooseAnotherChannel(Log));

    /// <summary>The bot lacks <paramref name="Missing" /> in the log's channel.</summary>
    public sealed record LogChannelCannotPost(
        SettingReference.Log Log,
        ChannelSnapshot Channel,
        Seq<DiscordPermission> Missing,
        Remedy Fix
    ) : SettingFinding(Log, Fix);

    /// <summary>The user command channel was deleted.</summary>
    public sealed record UserCommandChannelGone(SettingReference.UserCommandChannel Setting)
        : SettingFinding(Setting, new Remedy.ChooseAnotherChannel(Setting));

    /// <summary>The reward's role is managed by an integration: nobody can give it.</summary>
    public sealed record RewardRoleManaged(SettingReference.Reward Reward, RoleSnapshot Role)
        : SettingFinding(Reward, new Remedy.RemoveReward(Reward.Role));

    /// <summary>The reward's role is at or above the bot's highest role.</summary>
    public sealed record RewardRoleAboveBot(SettingReference.Reward Reward, RoleSnapshot Role)
        : SettingFinding(Reward, new Remedy.MoveBotAbove(Reward.Role));

    /// <summary>This case as a <see cref="SettingFinding" />.</summary>
    public SettingFinding As() => this;
}

/// <summary>A kind of setting finding, for the counter.</summary>
public enum SettingFindingKind
{
    LogChannelGone,
    LogChannelCannotHoldMessages,
    LogChannelCannotPost,
    UserCommandChannelGone,
    RewardRoleManaged,
    RewardRoleAboveBot,
}

/// <summary>A configured channel the layout doesn't hold, as Discord answered for it.</summary>
public closed record ChannelLookup
{
    /// <summary>A channel of this guild the layout leaves out: a thread.</summary>
    public sealed record Found(ChannelSnapshot Channel) : ChannelLookup;

    /// <summary>Deleted, or another guild's.</summary>
    public sealed record Gone : ChannelLookup;

    /// <summary>The bot can't see it.</summary>
    public sealed record Hidden : ChannelLookup;

    /// <summary>This case as a <see cref="ChannelLookup" />.</summary>
    public ChannelLookup As() => this;
}

/// <summary>The lookups the settings check needs: Discord asked about each configured channel the layout lacks.</summary>
public static class SettingsDiagnostics<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     Each distinct channel a reference names that the layout doesn't hold, looked up once: <c>NotFound</c> or
    ///     another guild's is <c>Gone</c>, <c>Forbidden</c> <c>Hidden</c>, one of this guild <c>Found</c>. Any other
    ///     failure fails the whole.
    /// </summary>
    public static Eff<RT, HashMap<ChannelId, ChannelLookup>> Lookups(
        GuildLayout layout,
        Seq<SettingReference> references
    ) =>
        Channels(references)
            .Filter(channel => layout.Channel(channel).IsNone)
            .Distinct()
            .Fold(
                Eff<RT, HashMap<ChannelId, ChannelLookup>>.Pure(
                    HashMap<ChannelId, ChannelLookup>()
                ),
                (sofar, channel) =>
                    sofar.Bind(found =>
                        Lookup(layout.Guild, channel)
                            .Map(lookup => found.AddOrUpdate(channel, lookup))
                    )
            );

    /// <summary>The channels the references name, in order.</summary>
    [Pure]
    public static Seq<ChannelId> Channels(Seq<SettingReference> references) =>
        references.Choose(reference =>
            reference switch
            {
                SettingReference.Log log => Some(log.Channel),
                SettingReference.UserCommandChannel setting => Some(setting.Channel),
                SettingReference.Entry(_, EntryTarget.Channel(var channel)) => Some(channel),
                SettingReference.Entry or SettingReference.Reward => Option<ChannelId>.None,
            }
        );

    private static Eff<RT, ChannelLookup> Lookup(GuildId guild, ChannelId channel) =>
        Discord<RT>
            .GetChannel(channel)
            .Match(
                found =>
                    Fin.Succ(
                        found.Guild == Some(guild)
                            ? new ChannelLookup.Found(found).As()
                            : new ChannelLookup.Gone().As()
                    ),
                error =>
                    error switch
                    {
                        NotFound => Fin.Succ(new ChannelLookup.Gone().As()),
                        Forbidden => Fin.Succ(new ChannelLookup.Hidden().As()),
                        _ => Fin.Fail<ChannelLookup>(error),
                    }
            )
            .Bind(result => result.Match(Eff<RT, ChannelLookup>.Pure, Eff<RT, ChannelLookup>.Fail));
}
