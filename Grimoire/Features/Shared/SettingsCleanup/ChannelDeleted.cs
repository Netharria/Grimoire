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
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The shell: copies the deleted channel or thread and hands the effect to the runner. DMs are ignored.</summary>
[UsedImplicitly]
internal sealed class ChannelDeletedHandler(EventRunner runner)
    : IEventHandler<ChannelDeletedEventArgs>,
        IEventHandler<ThreadDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, ChannelDeletedEventArgs args) =>
        this.Run(
            DeletedChannel.Of(
                args.Guild?.Id,
                args.Channel.Id,
                args.Channel.Name,
                sender.CurrentUser.Id,
                false
            )
        );

    public Task HandleEventAsync(DiscordClient sender, ThreadDeletedEventArgs args) =>
        this.Run(
            DeletedChannel.Of(
                args.Guild?.Id,
                args.Thread.Id,
                args.Thread.Name,
                sender.CurrentUser.Id,
                true
            )
        );

    private Task Run(Option<DeletedChannel> deleted) =>
        deleted.Match(
            found =>
                runner.Run(ChannelDeleted<GrimoireRuntime>.Handler, found.Guild, () =>
                    ChannelDeleted<GrimoireRuntime>.Run(found)
                ),
            () => Task.CompletedTask
        );
}

/// <summary>
///     A channel or thread Discord deleted, and the bot, who writes the change. The name is only for the moderation log
///     line, and a thread's event may come without one.
/// </summary>
public sealed record DeletedChannel(
    GuildId Guild,
    ChannelId Channel,
    Option<string> Name,
    ModeratorId Bot,
    bool Thread
)
{
    /// <summary>The deleted channel or thread; None outside a server. An empty name is no name.</summary>
    [Pure]
    public static Option<DeletedChannel> Of(
        ulong? guild,
        ulong channel,
        string? name,
        ulong bot,
        bool thread
    ) =>
        guild is null
            ? None
            : new DeletedChannel(
                new GuildId(guild.Value),
                new ChannelId(channel),
                DeletedNames.Of(name),
                new ModeratorId(bot),
                thread
            );
}

/// <summary>
///     A channel or thread is deleted in Discord: every setting of a module that's on that names it comes off, written
///     by the bot, and the moderators are told. A module that's off is neither read nor written.
/// </summary>
public static class ChannelDeleted<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "ConfiguredChannelDeleted";

    public static Eff<RT, Unit> Run(DeletedChannel deleted) =>
        from modules in Settings<RT>.Read<ModuleStates>(deleted.Guild)
        from removed in Cleanup<RT>.Many(
            deleted.Guild,
            deleted.Bot,
            modules,
            DeletedTargets.Channel(deleted.Channel)
        )
        from _ in SettingsCleanupTelemetry<RT>.Removed(
            removed,
            deleted.Thread ? CleanupTrigger.Thread : CleanupTrigger.Channel
        )
        from __ in Cleanup<RT>.Tell(
            deleted.Guild,
            removed,
            () => SettingsCleanupEmbeds.Issue(deleted, removed),
            () => SettingsCleanupEmbeds.Line(deleted, removed)
        )
        select unit;
}
