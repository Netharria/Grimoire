// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Extensions;

public static class CommandContextExtension
{
    extension(CommandContext ctx)
    {
        /// <summary>
        ///     The guild the command ran in, for commands under <c>[RequireGuild]</c>. Throws
        ///     <see cref="InvariantViolationException" /> when the command ran outside a guild.
        /// </summary>
        public DiscordGuild RequiredGuild
            => ctx.Guild ?? throw new InvariantViolationException(
                $"{ctx.Command.FullName} ran outside a guild; it needs [RequireGuild].");

        /// <summary>The member who ran the command. The same contract as <c>RequiredGuild</c>.</summary>
        public DiscordMember RequiredMember
            => ctx.Member ?? throw new InvariantViolationException(
                $"{ctx.Command.FullName} ran outside a guild; it needs [RequireGuild].");

        [Pure]
        public ChannelId GetChannelId() => new(ctx.Channel.Id);
    }
}
