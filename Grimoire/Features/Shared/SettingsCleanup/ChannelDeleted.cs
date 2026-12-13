// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The shell: copies the deleted channel or thread and hands the effect to the runner. DMs are ignored.</summary>
[UsedImplicitly]
internal sealed class ChannelDeletedHandler(EventRunner runner)
    : IEventHandler<ChannelDeletedEventArgs>, IEventHandler<ThreadDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, ChannelDeletedEventArgs args) =>
        args.Guild is null
            ? Task.CompletedTask
            : this.Run(new DeletedChannel(args.Guild.GetGuildId(), args.Channel.GetChannelId(),
                Optional(args.Channel.Name).Filter(name => name.Length > 0), new ModeratorId(sender.CurrentUser.Id),
                Thread: false));

    public Task HandleEventAsync(DiscordClient sender, ThreadDeletedEventArgs args) =>
        args.Guild is null
            ? Task.CompletedTask
            : this.Run(new DeletedChannel(args.Guild.GetGuildId(), new ChannelId(args.Thread.Id),
                Optional(args.Thread.Name).Filter(name => name.Length > 0), new ModeratorId(sender.CurrentUser.Id),
                Thread: true));

    private Task Run(DeletedChannel deleted) =>
        runner.Run(ChannelDeleted<GrimoireRuntime>.Handler, deleted.Guild,
            () => ChannelDeleted<GrimoireRuntime>.Run(deleted));
}

/// <summary>
///     A channel or thread Discord deleted, and the bot, who writes the change. The name is only for the moderation log
///     line, and a thread's event may come without one.
/// </summary>
public sealed record DeletedChannel(GuildId Guild, ChannelId Channel, Option<string> Name, ModeratorId Bot, bool Thread);

/// <summary>
///     A channel or thread is deleted in Discord: every setting of a module that's on that names it comes off, written
///     by the bot, and the moderators are told. A module that's off is neither read nor written.
/// </summary>
public static class ChannelDeleted<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>,
    Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "ConfiguredChannelDeleted";

    public static Eff<RT, Unit> Run(DeletedChannel deleted) =>
        from modules in Settings<RT>.Read<ModuleStates>(deleted.Guild)
        from removed in Cleanup<RT>.All(Cleanups(deleted, modules))
        from _ in SettingsCleanupTelemetry<RT>.Removed(removed,
            deleted.Thread ? CleanupTrigger.Thread : CleanupTrigger.Channel)
        from __ in Cleanup<RT>.Tell(deleted.Guild, removed,
            () => SettingsCleanupEmbeds.Issue(deleted, removed), () => SettingsCleanupEmbeds.Line(deleted, removed))
        select unit;

    private static Seq<Eff<RT, Seq<RemovedSetting>>> Cleanups(DeletedChannel deleted, ModuleStates modules) =>
    [
        Clean<GeneralConfig>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel)),
        Cleanup<RT>.WhenOn(modules, Module.Moderation,
            Clean<ModerationConfig>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.AntiSpam,
            Clean<SpamFilterOverrides>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.MessageLog,
            Clean<MessageLogConfig>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.MessageLog,
            Clean<MessageLogOverrides>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.UserLog,
            Clean<UserLogConfig>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.Leveling,
            Clean<LevelingConfig>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel))),
        Cleanup<RT>.WhenOn(modules, Module.Leveling,
            Clean<XpExclusions>(deleted, document => Cleanup.WithoutChannel(document, deleted.Channel)))
    ];

    private static Eff<RT, Seq<RemovedSetting>> Clean<T>(DeletedChannel deleted,
        Func<T, (T Document, Seq<RemovedSetting> Removed)> without)
        where T : class, ISettingsDocument<T> =>
        Cleanup<RT>.Clean(deleted.Guild, deleted.Bot, without);
}
