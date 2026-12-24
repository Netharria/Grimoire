// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>Which lock is in force in a channel, and the custom command privacy that follows from it.</summary>
public sealed class LocksInForceTests
{
    private readonly TestEnv _env = Env();

    public LocksInForceTests()
    {
        this._env.ThreadLocks.Has(Guild);
    }

    private Task<Fin<ChannelLockKind>> InForce(ChannelId channel) =>
        this._env.Run(LocksInForce<GrimoireRuntime>.At(Guild, channel, At));

    private void ChannelLocked() =>
        this._env.Database.Returns(
            LockSql.ChannelInForceName,
            RecordOf(AChannelLock(new ItemState.Active(At), At.AddHours(2)))
        );

    [Fact]
    public async Task A_locked_thread_is_a_thread_lock()
    {
        this._env.ThreadLocks.Add(Guild, ThreadId, At.AddHours(1)).Run();
        this.ChannelLocked();

        (await this.InForce(ThreadId)).ShouldSucceed().ShouldBe(ChannelLockKind.Thread);
    }

    [Fact]
    public async Task A_channel_lock_row_is_a_channel_lock()
    {
        this.ChannelLocked();

        (await this.InForce(TextId)).ShouldSucceed().ShouldBe(ChannelLockKind.Channel);
    }

    [Fact]
    public async Task Neither_is_no_lock() =>
        (await this.InForce(TextId)).ShouldSucceed().ShouldBe(ChannelLockKind.None);

    [Fact]
    public async Task Without_a_lock_a_custom_command_is_public_without_asking_discord()
    {
        (await this._env.Run(CustomCommandPrivacy<GrimoireRuntime>.Of(Invoked(TextId))))
            .ShouldSucceed()
            .ShouldBe(Privacy.Public);

        this._env.Journal.Entries.ShouldNotContain("discord Discord.PermissionsIn");
    }

    [Fact]
    public async Task Under_a_lock_that_holds_the_member_a_custom_command_is_private()
    {
        this.ChannelLocked();
        this._env.Discord.HasPermissions(TextId, Moderator, DiscordPermissions.None);

        (await this._env.Run(CustomCommandPrivacy<GrimoireRuntime>.Of(Invoked(TextId))))
            .ShouldSucceed()
            .ShouldBe(Privacy.Private);
    }

    private static Invocation Invoked(ChannelId channel) =>
        Slash("Command") with
        {
            Channel = channel,
        };
}
