// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.GuildLog;

/// <summary>The guild log queue: its gate and its counts.</summary>
public sealed class GuildLogTests
{
    private static readonly ChannelId _channel = new(70);

    private readonly TestEnv _env = new();
    private readonly Grimoire.Features.Shared.GuildLog.GuildLog _log;

    public GuildLogTests()
    {
        this._log = new Grimoire.Features.Shared.GuildLog.GuildLog(this._env.Settings);
    }

    private static GuildLogMessage Message =>
        GuildLogMessage.Text(Guild, GuildLogType.Moderation, At, "hi");

    private async Task<Fin<bool>> IsLogged(GuildLogType type)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await this._log.IsLogged(Guild, type).RunSafeAsync(linked.Env);
    }

    [Fact]
    public async Task The_moderation_log_needs_only_its_channel()
    {
        this._env.Settings.Has(Guild, new ModuleStates())
            .Has(Guild, new GeneralConfig { ModerationLogChannel = _channel });

        (await this.IsLogged(GuildLogType.Moderation)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task A_log_without_a_channel_is_not_logged()
    {
        this._env.Settings.Has(Guild, new GeneralConfig());

        (await this.IsLogged(GuildLogType.Moderation)).ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task A_log_of_a_module_turned_off_is_not_logged()
    {
        this._env.Settings.Has(Guild, new ModuleStates { MessageLog = false })
            .Has(Guild, new MessageLogConfig { DeleteLogChannel = _channel });

        (await this.IsLogged(GuildLogType.MessageDeleted)).ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task A_log_of_a_module_turned_on_with_its_channel_is_logged()
    {
        this._env.Settings.Has(Guild, new ModuleStates { MessageLog = true })
            .Has(Guild, new MessageLogConfig { DeleteLogChannel = _channel });

        (await this.IsLogged(GuildLogType.MessageDeleted)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task A_failed_settings_read_is_not_logged()
    {
        this._env.Settings.Fails(new Unavailable("down"));

        (await this.IsLogged(GuildLogType.Moderation)).ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task A_cancelled_settings_read_fails()
    {
        this._env.Settings.Fails(Errors.Cancelled);

        (await this.IsLogged(GuildLogType.Moderation)).ShouldFail();
    }

    [Fact]
    public async Task A_queued_post_is_pending_until_the_publisher_finishes_it()
    {
        var message = Message;
        await this._log.EnqueueAsync(message, TestContext.Current.CancellationToken);

        this._log.QueuedCount.ShouldBe(1);
        this._log.PendingCount.ShouldBe(1);
        this._log.Reader.TryRead(out var queued).ShouldBeTrue();
        queued.Message.ShouldBeSameAs(message);
        this._log.PendingCount.ShouldBe(1);

        this._log.Finished();

        this._log.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task A_post_refused_after_the_queue_closed_is_not_pending()
    {
        this._log.Complete();

        await Should.ThrowAsync<Exception>(async () =>
            await this._log.EnqueueAsync(Message, TestContext.Current.CancellationToken)
        );

        this._log.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task LogChannels_of_a_module_turned_off_is_none_even_with_a_channel()
    {
        this._env.Settings.Has(Guild, new ModuleStates { MessageLog = false })
            .Has(Guild, new MessageLogConfig { DeleteLogChannel = _channel });

        (await this._env.Run(LogChannels<GrimoireRuntime>.Of(Guild, GuildLogType.MessageDeleted)))
            .ShouldSucceed()
            .IsNone.ShouldBeTrue();
    }
}
