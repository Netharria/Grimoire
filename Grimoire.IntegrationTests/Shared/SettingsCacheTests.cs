// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.ModSettings;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Logging;
using Grimoire.IntegrationTests.Moderation;
using Grimoire.Settings.Domain.Documents;
using LogSetting = Grimoire.Features.Logging.Settings.MessageLogSetting;
using ModuleArgument = Grimoire.Features.Shared.Modules.ModuleChoice;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Settings cache invalidation. Each test reads a setting once so the cache holds it, changes it through a
///     command, and checks the next read sees the change. The last two tests edit the database directly, as a SQL
///     edit would.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class SettingsCacheTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string ModuleDisabledError = "This module is disabled in this server.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>After the delete log moves, the next delete is logged in the new channel.</summary>
    [Fact]
    public async Task MovingTheDeleteLog_AppliesToTheNextDelete()
    {
        await this._bot.ConfigureMessageLogAsync();
        await this.SetDeleteLogAsync(this.Guild.Announcements);
        await this.SendAndDeleteAsync();
        await this.WaitForDeleteLogInAsync(this.Guild.Announcements);

        await this.SetDeleteLogAsync(this.Guild.ModLog);
        await this.SendAndDeleteAsync();

        await this.WaitForDeleteLogInAsync(this.Guild.ModLog);
    }

    /// <summary>After /Mutes Set, both /Mute and the spam filter use the new role.</summary>
    [Fact]
    public async Task ChangingTheMuteRole_AppliesToTheNextMuteAndSpamMute()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var roleA = this._bot.Rest.CreateRole("Muted A");
        var roleB = this._bot.Rest.CreateRole("Muted B");
        await this._bot.SetMuteRoleAsync(roleA);
        await this.MuteAsync(this.Guild.User1);
        await this._bot.Rest.WaitForRequestAsync(this.IsRoleGrant(this.Guild.User1, roleA));
        await this._bot.RunSlashCommandAndWaitAsync(
            "unmute",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1)
        );

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "mutes",
                this.Guild.Admin,
                SlashOption.Subcommand("set", SlashOption.Role("role", roleB))
            )
        ).Description.ShouldBe(
            $"Will now use <@&{roleB}> for muting members. Run `/Diagnostics Fix` so it's denied in every channel."
        );
        await this.MuteAsync(this.Guild.User1);
        await this._bot.Rest.WaitForRequestAsync(this.IsRoleGrant(this.Guild.User1, roleB));
        await this._bot.RunSlashCommandAndWaitAsync(
            "unmute",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1)
        );
        for (var i = 0; i < 6; i++)
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "buy cheap gold now");
            await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
        }

        (
            await GrimoireTestBot.EventuallyAsync(
                () =>
                    Task.FromResult(
                        this._bot.Rest.Requests.Count(this.IsRoleGrant(this.Guild.User1, roleB))
                    ),
                count => count >= 2
            )
        ).ShouldBe(2, "the spam filter's mute uses role B as well");
        this._bot.Rest.Requests.Count(this.IsRoleGrant(this.Guild.User1, roleA)).ShouldBe(1);
        (await this._bot.MuteRoleAsync()).ShouldBe(new RoleId(roleB));
    }

    /// <summary>
    ///     When a thread lock expires, the processor takes it out of the index, so the next post stays.
    /// </summary>
    [Fact]
    public async Task AnExpiredThreadLock_StopsDeletingPostsAtOnce()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(1));
        var first = this._bot.SendMessage(this.Guild.User1, thread, "deleted");
        await this._bot.Rest.WaitForRequestAsync(IsMessageDelete(thread, first));
        await database.Rows.Execute(
            ModerationRows.EndLocksAt(
                new ChannelId(thread.Id),
                DateTimeOffset.UtcNow.AddSeconds(-1)
            )
        );

        await this._bot.RunEffectTickAsync<LockProcessor>();
        var second = this._bot.SendMessage(this.Guild.User1, thread, "stays");

        (await this._bot.SentAfterSettlingAsync(IsMessageDelete(thread, second))).ShouldBeFalse();
    }

    /// <summary>A shorter auto-pardon window applies to the next /SinLog.</summary>
    [Fact]
    public async Task ShorteningAutoPardon_HidesOlderSinsInTheNextSinLog()
    {
        await database.Rows.SeedSinAsync(
            SinType.Warn,
            new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id)),
            new UserId(this.Guild.User1.Id),
            this.GuildId,
            DateTimeOffset.UtcNow.AddDays(-3)
        );

        (await this.SinLogAsync()).Description.ShouldNotBeNull().ShouldContain(" : Warn**");

        await this._bot.RunSlashCommandAndWaitAsync(
            "mod_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "auto_pardon",
                SlashOption.Enum("duration_type", PardonUnit.Days),
                SlashOption.Integer("duration_amount", 1)
            )
        );

        (await this.SinLogAsync()).Description.ShouldBe(
            "Nothing inside the auto-pardon window.\n\n"
                + "**Older than the auto-pardon window:** 1 warn. Use `show: Full` to list them."
        );
    }

    /// <summary>Moving the user command channel makes /Level public in the new one and private in the old.</summary>
    [Fact]
    public async Task MovingTheUserCommandChannel_AppliesToTheNextLevel()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetUserCommandChannelAsync(this.Guild.General);
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "level",
                this.Guild.User1
            )
        ).IsEphemeral.ShouldBeFalse();

        await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.ModLog,
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "user_commands",
                SlashOption.Enum("option", ChannelOption.CurrentChannel)
            )
        );

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.ModLog,
                "level",
                this.Guild.User1
            )
        ).IsEphemeral.ShouldBeFalse();
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "level",
                this.Guild.User1
            )
        ).IsEphemeral.ShouldBeTrue();
    }

    /// <summary>A setting changed directly in the database is not seen until the bot restarts.</summary>
    [Fact]
    public async Task ADirectDatabaseEdit_IsStaleUntilARestart()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        (await this.LevelAsync()).Description.ShouldNotBe(ModuleDisabledError);

        await this.DisableLevelingInTheDatabaseAsync();

        (await this.LevelAsync()).Description.ShouldNotBe(
            ModuleDisabledError,
            "the cache still says Leveling is on"
        );
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);
        (await this.LevelAsync()).Description.ShouldBe(ModuleDisabledError);
    }

    /// <summary>
    ///     After a direct database edit, setting the value the database already holds should still clear the
    ///     stale cache. Today the write is "not modified", returns before clearing the cache, and the old value stays.
    /// </summary>
    [Fact(
        Skip = "Fails: a not-modified write returns before RemoveAsync, so the stale cached value stays. KI-103"
    )]
    public async Task SettingTheValueTheDatabaseHolds_ClearsAStaleCache()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        (await this.LevelAsync()).Description.ShouldNotBe(ModuleDisabledError);
        await this.DisableLevelingInTheDatabaseAsync();

        await this._bot.RunSlashCommandAndWaitAsync(
            "modules",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("module", ModuleArgument.Leveling),
                SlashOption.Boolean("enable", false)
            )
        );

        (await this.LevelAsync()).Description.ShouldBe(ModuleDisabledError);
    }

    private async Task DisableLevelingInTheDatabaseAsync()
    {
        var modules = await SettingsRows.LatestParsed<ModuleStates>(database.Rows, this.GuildId);
        await SettingsRows.AddNextVersion(
            database.Rows,
            this.GuildId,
            modules with
            {
                Leveling = false,
            }
        );
    }

    private Task<FakeReply> LevelAsync() =>
        this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1);

    private Task<FakeReply> SinLogAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "sin_log",
            this.Guild.Moderator,
            SlashOption.Enum("type", SinQueryType.All),
            SlashOption.User("user", this.Guild.User1)
        );

    private async Task MuteAsync(FakeUser target) =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "mute",
                this.Guild.Admin,
                SlashOption.User("user", target),
                SlashOption.String("duration", "1h")
            )
        ).IsEphemeral.ShouldBeFalse();

    private Task<FakeReply> SetDeleteLogAsync(FakeChannel channel) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "log",
            this.Guild.Admin,
            SlashOption.Group(
                "message",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", LogSetting.DeleteLog),
                    SlashOption.Enum("option", ChannelOption.SelectChannel),
                    SlashOption.Channel("value", channel)
                )
            )
        );

    private async Task SendAndDeleteAsync()
    {
        var messageId = this._bot.SendMessage(
            this.Guild.User1,
            this.Guild.General,
            "logged then deleted"
        );
        await GrimoireTestBot.EventuallyAsync(
            async () => await database.Rows.IsSavedAsync(messageId),
            saved => saved
        );
        this._bot.DeleteMessage(messageId, this.Guild.General);
    }

    private Task<RecordedRequest> WaitForDeleteLogInAsync(FakeChannel channel) =>
        this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{channel.Id}/messages"
            && request.Json?["embeds"]?[0]?["author"]?["name"]?.GetValue<string>()
                == $"Message deleted in #{this.Guild.General.Name}"
        );

    private Func<RecordedRequest, bool> IsRoleGrant(FakeUser user, ulong roleId) =>
        request =>
            request.Method == HttpMethod.Put
            && request.Path == $"guilds/{this.Guild.Id}/members/{user.Id}/roles/{roleId}";

    private static Func<RecordedRequest, bool> IsMessageDelete(
        FakeChannel channel,
        ulong messageId
    ) =>
        request =>
            request.Method == HttpMethod.Delete
            && request.Path == $"channels/{channel.Id}/messages/{messageId}";
}
