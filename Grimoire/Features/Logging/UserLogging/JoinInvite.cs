// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>Which invite a member joined through, as far as the bot can tell.</summary>
public abstract record InviteUsed
{
    private InviteUsed()
    {
    }

    /// <summary>The <c>grimoire.join.invite</c> tag.</summary>
    public abstract string Tag { get; }

    /// <param name="Uses">The invite's uses, this join included.</param>
    public sealed record Invite(InviteUrl Url, int Uses, Option<Username> Creator) : InviteUsed
    {
        public override string Tag => "invite";
    }

    public sealed record Vanity : InviteUsed
    {
        public override string Tag => "vanity";
    }

    /// <summary>The bot lacks Manage Server, so it can't list invites.</summary>
    public sealed record CannotSee : InviteUsed
    {
        public override string Tag => "cannot_see";
    }

    /// <summary>The invites were listed and none explains the join, or the listing failed.</summary>
    public sealed record Unknown : InviteUsed
    {
        public override string Tag => "unknown";
    }

    /// <summary>
    ///     Vanity only when the invites could be listed, none matched and the guild has a vanity URL. A refused listing
    ///     is <see cref="CannotSee" />. Pure.
    /// </summary>
    [Pure]
    public static InviteUsed Of(Fin<Option<Domain.Invite>> matched, bool hasVanityUrl) =>
        matched.Match(
            Succ: found => found.Match<InviteUsed>(
                Some: invite => new Invite(invite.Url, invite.Uses, Optional(invite.Inviter)),
                None: () => hasVanityUrl ? new Vanity() : new Unknown()),
            Fail: error => error is Forbidden ? new CannotSee() : new Unknown());
}

/// <summary>Reads which invite a join used.</summary>
public interface IInviteIO
{
    /// <summary>Lists the guild's invites and matches the join. Never fails: a failed listing is logged and Unknown.</summary>
    IO<InviteUsed> Used(GuildId guild);
}

public static class Invites<RT> where RT : Has<Eff<RT>, IInviteIO>
{
    public static Eff<RT, InviteUsed> Used(GuildId guild) =>
        Has<Eff<RT>, RT, IInviteIO>.ask.As().Bind(invites => invites.Used(guild).As());
}

/// <summary>Reads the invite used from <see cref="IInviteService" />'s snapshot of each invite's uses.</summary>
internal sealed partial class LiveInviteIO(IServiceProvider services, ILogger<LiveInviteIO> logger) : IInviteIO
{
    public IO<InviteUsed> Used(GuildId guild) =>
        IO.liftAsync(async _ =>
        {
            try
            {
                var discordGuild = await services.GetRequiredService<DiscordClient>().GetGuildAsync(guild.Value);
                var listed = await discordGuild.GetGuildInvitesAsync();
                Fin<Option<Invite>> matched = listed is null
                    ? new Forbidden("The bot needs Manage Server to list invites.")
                    : Optional(services.GetRequiredService<IInviteService>().CalculateInviteUsed(listed));
                return InviteUsed.Of(matched, !string.IsNullOrWhiteSpace(discordGuild.VanityUrlCode));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogListingFailed(logger, ex, guild.Value);
                return new InviteUsed.Unknown();
            }
        });

    [LoggerMessage(LogLevel.Warning, "Could not tell which invite a join used in guild {GuildId}")]
    static partial void LogListingFailed(ILogger logger, Exception ex, ulong guildId);
}
