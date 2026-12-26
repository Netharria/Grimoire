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
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.GuildStatus;

/// <summary>Shows the status after the guild download, at every phrase change.</summary>
internal sealed class GuildStatusRotation(GrimoireEnv env)
    : EffectBackgroundService(env, ShowGuildStatus.Every)
{
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from downloaded in Discord<GrimoireRuntime>.GuildsDownloaded
        from _ in Effect.When(
            downloaded,
            this.Items.Item("status", ShowGuildStatus<GrimoireRuntime>.Show)
        )
        select unit;
}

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
    /// <summary>How long each phrase is shown.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    /// <summary>The phrases shown in turn, each given the server count and its noun.</summary>
    public static readonly Seq<Func<string, string>> Phrases =
    [
        servers => $"Casting protective wards on {servers}",
        servers => $"Scrying into {servers}",
        servers => $"Brewing potions for {servers}",
        servers => $"Inscribing runes across {servers}",
        servers => $"Tending the familiars of {servers}",
        servers => $"Reading the tea leaves of {servers}",
    ];

    /// <summary>The custom status text for <paramref name="servers" /> servers at <paramref name="now" />.</summary>
    [Pure]
    public static string Text(int servers, DateTimeOffset now) =>
        Phrases[Slot(now)](servers == 1 ? "1 server" : $"{servers} servers");

    /// <summary>The index of the phrase shown at <paramref name="now" />: the next one every <see cref="Every" />.</summary>
    [Pure]
    public static int Slot(DateTimeOffset now) =>
        (int)(now.ToUnixTimeSeconds() / (long)Every.TotalSeconds % Phrases.Count);
}

public static class ShowGuildStatus<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public const string Handler = "GuildStatus";

    /// <summary>Counts the guilds in DSharpPlus's cache and shows the count in the current phrase.</summary>
    public static Eff<RT, Unit> Show =>
        from guilds in Discord<RT>.JoinedGuilds
        from now in Clock<RT>.UtcNow
        from _ in Discord<RT>.ShowStatus(ShowGuildStatus.Text(guilds.Count, now))
        select unit;
}
