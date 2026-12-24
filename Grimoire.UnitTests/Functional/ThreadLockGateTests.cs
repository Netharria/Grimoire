// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Functional.Fakes.CommandCall;

namespace Grimoire.UnitTests.Functional;

/// <summary>The rule for commands under a thread lock.</summary>
public sealed class ThreadLockGateDecideTests
{
    [Fact]
    public void WithoutALock_TheCommandKeepsItsPrivacy()
    {
        ThreadLockGate
            .Decide(false, InvocationKind.Text, Privacy.Public)
            .ShouldBe(new LockedCall.Run(Privacy.Public));
        ThreadLockGate
            .Decide(false, InvocationKind.Slash, Privacy.PrivateByDirectMessage)
            .ShouldBe(new LockedCall.Run(Privacy.PrivateByDirectMessage));
    }

    [Fact]
    public void UnderALock_ASlashCommandRepliesPrivately()
    {
        ThreadLockGate
            .Decide(true, InvocationKind.Slash, Privacy.Public)
            .ShouldBe(new LockedCall.Run(Privacy.Private));
    }

    [Fact]
    public void UnderALock_ATextCommandIsSilent()
    {
        ThreadLockGate
            .Decide(true, InvocationKind.Text, Privacy.Public)
            .ShouldBeOfType<LockedCall.Silent>();
    }
}

/// <summary>The command boundary in a locked thread.</summary>
public sealed class ThreadLockGateTests
{
    private static readonly UserId _member = new(40);

    private static readonly Reply _done = Reply.Of(GrimoireColor.Purple, "done");

    private readonly TestEnv _env = Env();
    private bool _acted;

    public ThreadLockGateTests()
    {
        this._env.Discord.Has(Member(_member, 1));
        this._env.Discord.HasPermissions(ThreadId, _member, DiscordPermissions.None);
    }

    private static Invocation In(UserId user, InvocationKind kind) =>
        new("level", kind, Guild, ThreadId, user, DiscordPermissions.None, TestEnv.Start);

    private ThreadLockGateTests Locked()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, TestEnv.Start.AddHours(1)));
        return this;
    }

    private ThreadLockGateTests Unlocked()
    {
        this._env.ThreadLocks.Has(Guild);
        return this;
    }

    private Task<Fin<CommandOutcome>> Run(Invocation invocation) =>
        this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                invocation,
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                _ => Success<Error, int>(1),
                _ =>
                    Eff<CommandRuntime, Reply>.Lift(() =>
                    {
                        this._acted = true;
                        return _done;
                    })
            )
        );

    [Fact]
    public async Task AText_FromALockedMember_IsNotRunOrAnswered()
    {
        (await this.Locked().Run(In(_member, InvocationKind.Text)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.ThreadLocked);

        this._acted.ShouldBeFalse();
        this._env.Command.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASlash_FromALockedMember_RepliesPrivately()
    {
        (await this.Locked().Run(In(_member, InvocationKind.Slash)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._acted.ShouldBeTrue();
        this._env.Command.Calls[0].ShouldBe(new Deferred(Delivery.Ephemeral));
    }

    [Fact]
    public async Task AModerator_IsSpared()
    {
        (await this.Locked().Run(In(Moderator, InvocationKind.Text)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._env.Command.Calls[0].ShouldBe(new Deferred(Delivery.Public));
    }

    [Fact]
    public async Task WithoutALock_NoPermissionsAreRead()
    {
        (await this.Unlocked().Run(In(_member, InvocationKind.Text)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._env.Command.Calls[0].ShouldBe(new Deferred(Delivery.Public));
        this._env.Journal.Entries.ShouldNotContain(PermissionsIn);
    }

    [Fact]
    public async Task AFailedLockCheck_RunsTheCommandAsUsual()
    {
        this._env.Discord.Fails("Discord.PermissionsIn", FakeDiscord.Outage());

        (await this.Locked().Run(In(_member, InvocationKind.Text)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._acted.ShouldBeTrue();
        this._env.Command.Calls[0].ShouldBe(new Deferred(Delivery.Public));
    }
}
