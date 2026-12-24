// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.IntegrationTests.CustomCommands;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Logging;
using Grimoire.IntegrationTests.Moderation;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Multi-guild isolation. The bot is in two guilds, A and B, that share their users
///     but have their own channels, roles and settings. Nothing done in one should show or act in the other.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class MultiGuildTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild A => this._bot.Guild;
    private FakeGuild B => this._bot.SecondGuild!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureModerationAsync(this.B);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task BothGuildsMembers_AreSyncedAtStartup()
    {
        var guilds = await GrimoireTestBot.EventuallyAsync(
            async () =>
                (await database.Rows.DisplayNamesAsync(new UserId(this.A.User1.Id)))
                    .Map(row => new GuildId(unchecked((ulong)row.GuildId)))
                    .ToList(),
            rows => rows.Count >= 2
        );

        guilds.ShouldBe([new GuildId(this.A.Id), new GuildId(this.B.Id)], true);
    }

    /// <summary>A module turned on in A stays off in B.</summary>
    [Fact]
    public async Task ModuleSettings_AreSeparate()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);

        (
            await this._bot.RunSlashCommandAndWaitAsync(this.B.General, "level", this.B.User1)
        ).Description.ShouldBe("This module is disabled in this server.");
        (await this._bot.RunSlashCommandAndWaitAsync(this.A.General, "level", this.A.User1))
            .Embed!["title"]
            .ShouldNotBeNull();
    }

    /// <summary>Banning in B bans only in B, records the sin in B, and logs to B's mod log.</summary>
    [Fact]
    public async Task ABanInB_OnlyAffectsB()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            this.B.General,
            "ban",
            this.B.Moderator,
            SlashOption.User("user", this.B.User1),
            SlashOption.String("reason", "spam")
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path == $"guilds/{this.B.Id}/bans/{this.B.User1.Id}"
        );
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path.StartsWith($"guilds/{this.A.Id}/bans", StringComparison.Ordinal)
        );
        (await database.Rows.SinsAsync())
            .Map(sin => sin.GuildId)
            .ShouldBe([new GuildId(this.B.Id)]);
        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.B.ModLog.Id}/messages"
        );
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse(
            "A's mod log stays quiet"
        );
    }

    /// <summary>Muting in B uses B's mute role and records the mute in B.</summary>
    [Fact]
    public async Task AMuteInB_OnlyAffectsB()
    {
        await this._bot.SetMuteRoleAsync(this.B.KickerRoleId, this.B);

        await this._bot.RunSlashCommandAndWaitAsync(
            this.B.General,
            "mute",
            this.B.Moderator,
            SlashOption.User("user", this.B.User1),
            SlashOption.String("duration", "1h")
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"guilds/{this.B.Id}/members/{this.B.User1.Id}/roles/{this.B.KickerRoleId}"
        );
        this.B.GetMember(this.B.User1).RoleIds.ShouldContain(this.B.KickerRoleId);
        this.A.GetMember(this.A.User1).RoleIds.ShouldBeEmpty();
        (
            await this._bot.MuteInForceAsync(new GuildId(this.B.Id), new UserId(this.B.User1.Id))
        ).IsSome.ShouldBeTrue();
        (
            await this._bot.MuteInForceAsync(new GuildId(this.A.Id), new UserId(this.A.User1.Id))
        ).IsNone.ShouldBeTrue();
    }

    /// <summary>Sins from A don't show in B's sin log.</summary>
    [Fact]
    public async Task SinsFromA_DoNotShowInB()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            this.A.General,
            "warn",
            this.A.Moderator,
            SlashOption.User("user", this.A.User1),
            SlashOption.String("reason", "rude in A")
        );

        var inB = await this._bot.RunSlashCommandAndWaitAsync(
            this.B.General,
            "sin_log",
            this.B.Moderator,
            SlashOption.Enum("type", SinQueryType.All),
            SlashOption.User("user", this.B.User1)
        );

        (inB.Description ?? string.Empty).ShouldNotContain("rude in A");
        var inA = await this._bot.RunSlashCommandAndWaitAsync(
            this.A.General,
            "sin_log",
            this.A.Moderator,
            SlashOption.Enum("type", SinQueryType.All),
            SlashOption.User("user", this.A.User1)
        );
        inA.Description.ShouldNotBeNull().ShouldContain("rude in A");
    }

    /// <summary>XP earned in A doesn't count in B.</summary>
    [Fact]
    public async Task XpFromA_DoesNotCountInB()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Leveling, true, this.B);
        this._bot.SendMessage(this.A.User1, this.A.General, "hello");
        (
            await GrimoireTestBot.EventuallyAsync(
                async () =>
                    (await database.Rows.EntriesAsync(new GuildId(this.A.Id))).Count
                    + (await database.Rows.EntriesAsync(new GuildId(this.B.Id))).Count,
                count => count == 1
            )
        ).ShouldBe(1);

        var inB = (
            await this._bot.RunSlashCommandAndWaitAsync(this.B.General, "level", this.B.User1)
        ).Embed!;

        inB["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "XP")![
            "value"
        ]!
            .GetValue<string>()
            .ShouldBe("0");
    }

    /// <summary>A custom command learned in A can't be triggered in B, and B can have its own of the same name.</summary>
    [Fact]
    public async Task CustomCommands_AreSeparate()
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.SetModuleAsync(Module.Commands, true, this.B);
        await this._bot.LearnCommandAsync("hello", "from A", guild: this.A);

        this._bot.SendMessage(this.B.User1, this.B.General, "!hello");
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.B.General.Id}/messages"
            )
        ).ShouldBeFalse();

        await this._bot.LearnCommandAsync("hello", "from B", guild: this.B);
        this._bot.SendMessage(this.B.User1, this.B.General, "!hello");

        (
            await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.B.General.Id}/messages"
            )
        ).Json!["content"]!
            .GetValue<string>()
            .ShouldBe("from B");
        (
            await GrimoireTestBot.EventuallyAsync(
                async () => (await database.Rows.UsesAsync()).Count,
                count => count == 1
            )
        ).ShouldBe(1);
    }

    /// <summary>With a mute role only in A, a mute in B says B has none.</summary>
    [Fact]
    public async Task AMuteInB_DoesNotUseAsMuteRole()
    {
        await this._bot.SetMuteRoleAsync(this.A.KickerRoleId, this.A);

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.B.General,
                "mute",
                this.B.Moderator,
                SlashOption.User("user", this.B.User1),
                SlashOption.String("duration", "1h")
            )
        ).Description.ShouldBe(
            "The mute role is not configured. Please configure it before using this command."
        );
    }

    /// <summary>B's /Mutes View shows B's own setting, not A's.</summary>
    [Fact]
    public async Task MutesViewInB_ShowsBsOwnSetting()
    {
        await this._bot.SetMuteRoleAsync(this.A.KickerRoleId, this.A);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.B.General,
            "mutes",
            this.B.Admin,
            SlashOption.Subcommand("view")
        );

        reply.Description.ShouldNotBeNull().ShouldStartWith("**Mute role:** Off\n");
    }

    /// <summary>Locking A's #general leaves B's #general alone.</summary>
    [Fact]
    public async Task ALockInA_LeavesBAlone()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            this.A.General,
            "lock",
            this.A.Moderator,
            SlashOption.String("duration", "1h")
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path.StartsWith(
                $"channels/{this.A.General.Id}/permissions/",
                StringComparison.Ordinal
            )
        );
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Path.StartsWith(
                    $"channels/{this.B.General.Id}/permissions/",
                    StringComparison.Ordinal
                )
            )
        ).ShouldBeFalse();
        (await database.Rows.AllChannelLocks())
            .Map(channelLock => channelLock.Guild)
            .ShouldBe([new GuildId(this.A.Id)]);
    }
}
