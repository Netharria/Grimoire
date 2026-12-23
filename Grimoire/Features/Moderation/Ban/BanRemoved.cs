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
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>The unban event's shell: it copies the ids and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class BanRemovedHandler(EventRunner runner)
    : IEventHandler<GuildBanRemovedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildBanRemovedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(BanRemoved<GrimoireRuntime>.Handler, guild, () =>
            BanRemoved<GrimoireRuntime>.Handle(guild, user)
        );
    }
}

/// <summary>
///     <c>GUILD_BAN_REMOVE</c>: logs the newest ban sin of the user, who banned them and who unbanned them. An unban
///     with no ban on record logs nothing.
/// </summary>
public static class BanRemoved<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IBanHandoffIO>,
        Has<Eff<RT>, IGuildLogIO>
{
    public const string Handler = "BanRemoved";

    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>
            .IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Log(guild, user) : Effect.Done<RT>());

    /// <summary>Takes <c>/Unban</c>'s claim first, so an unban with no ban sin still clears it, then logs.</summary>
    private static Eff<RT, Unit> Log(GuildId guild, UserId user) =>
        from claim in BanHandoff<RT>.TakeUnban(guild, user)
        from latest in Db<RT>.QueryOptional<SinSql.LatestBanRow>(SinSql.LatestBan(guild, user))
        from _ in Effect.ForSome(latest, row =>
            from unbannedBy in claim.Match(
                moderator => Eff<RT, Option<ModeratorId>>.Pure(Some(moderator)),
                () => WhoUnbanned(guild, user)
            )
            from now in Clock<RT>.UtcNow
            from posted in GuildLogs<RT>.Post(
                guild,
                GuildLogType.Moderation,
                Eff<RT, GuildLogMessage>.Pure(
                    GuildLogMessage.Embed(
                        guild,
                        GuildLogType.Moderation,
                        now,
                        BanRemoved.UnbanLogged(user, row.ToLatestBan(), unbannedBy, now)
                    )
                )
            )
            select posted
        )
        select unit;

    /// <summary>An unban made outside the bot: who did it, from the audit log. Any failure leaves it out.</summary>
    private static Eff<RT, Option<ModeratorId>> WhoUnbanned(GuildId guild, UserId user) =>
        Boundary<RT>
            .Attempt(Discord<RT>.FindAuditLogEntry(guild, AuditLogAction.Unban, user))
            .Map(found =>
                found.Match(
                    entry =>
                        entry.Bind(value => value.Responsible).Map(id => new ModeratorId(id.Value)),
                    _ => Option<ModeratorId>.None
                )
            );
}

public static class BanRemoved
{
    /// <summary>The unban's mod log post: the ban's sin, who banned and who unbanned, each when known.</summary>
    [Pure]
    public static DiscordEmbed UnbanLogged(
        UserId user,
        LatestBan ban,
        Option<ModeratorId> unbannedBy,
        DateTimeOffset at
    )
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unbanned")
            .AddField("User", MentionText.Of(user), true)
            .AddField("Sin Id", $"**{ban.Sin}**", true);
        ModerationEmbeds
            .MentionOf(ban.BannedBy)
            .IfSome(value => embed.AddField("Banned by", value, true));
        unbannedBy.IfSome(value => embed.AddField("Unbanned by", MentionText.Of(value), true));
        return embed.WithColor(GrimoireColor.Green).WithTimestamp(at).Build();
    }
}
