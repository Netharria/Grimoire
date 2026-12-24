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
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.GuildStatus;

/// <summary>Shows how many servers the bot is in, when the download finishes and when it joins or leaves one.</summary>
[UsedImplicitly]
internal sealed class GuildStatusEvents(EventRunner runner)
    : IEventHandler<GuildDownloadCompletedEventArgs>,
        IEventHandler<GuildCreatedEventArgs>,
        IEventHandler<GuildDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildCreatedEventArgs args) =>
        this.Show(args.Guild.GetGuildId());

    private Task Show(Option<GuildId> guild) =>
        runner.Run(ShowGuildStatus<GrimoireRuntime>.Handler, guild, () =>
            ShowGuildStatus<GrimoireRuntime>.Show
        );

    public Task HandleEventAsync(DiscordClient sender, GuildDeletedEventArgs args) =>
        this.Show(args.Guild.GetGuildId());

    public Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs args) =>
        this.Show(None);
}

public static class ShowGuildStatus
{
    /// <summary>The "Watching …" text for <paramref name="servers" /> servers.</summary>
    [Pure]
    public static string Text(int servers) => servers == 1 ? "1 server." : $"{servers} servers.";
}

public static class ShowGuildStatus<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    public const string Handler = "GuildStatus";

    /// <summary>Counts the guilds in DSharpPlus's cache and shows the count.</summary>
    public static Eff<RT, Unit> Show =>
        from guilds in Discord<RT>.JoinedGuilds
        from _ in Discord<RT>.ShowStatus(ShowGuildStatus.Text(guilds.Count))
        select unit;
}
