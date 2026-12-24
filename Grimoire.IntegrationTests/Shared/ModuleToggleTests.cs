// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.IntegrationTests.CustomCommands;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Logging;
using Grimoire.IntegrationTests.Moderation;
using ModuleArgument = Grimoire.Features.Shared.Modules.ModuleChoice;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The module-toggle matrix: what stops, and what keeps working, while a module is off.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class ModuleToggleTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string ModuleDisabledError = "This module is disabled in this server.";
    private const ulong TextLock = (1UL << 11) | (1UL << 38) | (1UL << 12) | (1UL << 6);

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>With Leveling off, messages earn nothing and /UserInfo leaves out the level fields.</summary>
    [Fact]
    public async Task LevelingOff_EarnsNoXp_AndUserInfoHasNoLevelFields()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, false);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");

        (await this._bot.AfterSettlingAsync(() => this.XpOfAsync(this.Guild.User1))).ShouldBe(0);
        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync(
                "user_info",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1)
            )
        ).Embed!;
        FieldNames(embed).ShouldNotContain("Level");
        FieldNames(embed).ShouldNotContain("Can Gain Xp");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     The event reads the same cached module flag the commands do, so turning Leveling off after it was
    ///     read stops XP straight away. The second sender has no timeout running.
    /// </summary>
    [Fact]
    public async Task DisablingLeveling_AfterItWasRead_StopsXpAtOnce()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "first");
        (await this.WaitForXpAsync(this.Guild.User1)).ShouldBeGreaterThan(0);

        await this.SetModuleByCommandAsync(ModuleArgument.Leveling, false);
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "second");

        (await this._bot.AfterSettlingAsync(() => this.XpOfAsync(this.Guild.Moderator))).ShouldBe(
            0
        );
    }

    /// <summary>
    ///     A nickname change while UserLog is off is stored but not logged. Once UserLog is back on, the next change
    ///     logs the value set while it was off as "Before".
    /// </summary>
    [Fact]
    public async Task UserLogOff_StoresTheNicknameChangeWithoutLoggingIt_AndTheNextLogStartsFromIt()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.UserLog, false);
        await this._bot.SetLogChannelAsync(GuildLogType.NicknameUpdated, this.Guild.ModLog);

        this._bot.UpdateProfile(this.Guild.User1, "second");

        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.GetValue<string>()
                    == "Display Name Updated"
            )
        ).ShouldBeFalse();
        (await this.NicknamesOfAsync(this.Guild.User1)).ShouldContain("second");

        await this._bot.SetModuleAsync(Module.UserLog, true);
        this._bot.UpdateProfile(this.Guild.User1, "third");

        var embed = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == "Display Name Updated"
        );
        Field(embed, "Before").ShouldBe("second");
        Field(embed, "After").ShouldBe("third");
    }

    /// <summary>
    ///     A message saved while MessageLog was on and deleted while it is off gets no delete entry and no log.
    ///     Turning the log back on finds the row still there, with no delete entry.
    /// </summary>
    [Fact]
    public async Task MessageLogOff_ADeleteOfASavedMessage_IsNotRecorded()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        var messageId = this._bot.SendMessage(
            this.Guild.User1,
            this.Guild.General,
            "saved while on"
        );
        (
            await GrimoireTestBot.EventuallyAsync(
                () => this.MessageSavedAsync(messageId),
                saved => saved
            )
        ).ShouldBeTrue();

        await this._bot.SetModuleAsync(Module.MessageLog, false);
        this._bot.DeleteMessage(messageId, this.Guild.General);

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        await this._bot.SetModuleAsync(Module.MessageLog, true);
        (await this.MessageSavedAsync(messageId)).ShouldBeTrue();
        (await database.Rows.HistoryAsync(messageId, MessageHistoryKind.Deleted)).ShouldBeEmpty();
    }

    /// <summary>With Moderation off, a ban and unban from Discord's client are neither recorded nor logged.</summary>
    [Fact]
    public async Task ModerationOff_ClientBanAndUnban_LeaveNoSinAndNoLog()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.ModLog);
        await this._bot.SetModuleAsync(Module.Moderation, false);

        this._bot.BanFromClient(this.Guild.Admin, this.Guild.User1, "client ban");
        await this._bot.SettleAsync();
        this._bot.UnbanFromClient(this.Guild.Admin, this.Guild.User1);

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        (await database.Rows.CountsAsync()).Sins.ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Turning Moderation off does not stop running mutes and locks from expiring and being logged.</summary>
    [Fact]
    public async Task ModerationOff_MutesAndLocksStillExpire()
    {
        await this._bot.ConfigureModerationAsync();
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(muteRoleId);
        await this.SeedExpiredMuteAsync(this.Guild.User1, muteRoleId);
        await this.SeedExpiredChannelLockAsync(this.Guild.General);
        await this._bot.SetModuleAsync(Module.Moderation, false);

        await this._bot.RunEffectTickAsync<MuteProcessor>();
        await this._bot.RunEffectTickAsync<LockProcessor>();

        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(muteRoleId);
        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((0UL, 0UL));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"Mute on {this.Guild.User1.Mention} has expired."
        );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"Lock on {this.Guild.General.Mention} has expired."
        );
        (await database.Rows.AllMutes())
            .Count(mute => mute.State is not ItemState.Active)
            .ShouldBe(1);
        (await database.Rows.AllChannelLocks())
            .Count(channelLock => channelLock.State is not ItemState.Active)
            .ShouldBe(1);
    }

    /// <summary>With Commands off, a learned command answers neither its text trigger nor /Command.</summary>
    [Fact]
    public async Task CommandsOff_NeitherTheTextTriggerNorTheSlashCommandAnswers()
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.LearnCommandAsync("hello", "Hello there!");
        await this._bot.SetModuleAsync(Module.Commands, false);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );

        reply.Description.ShouldBe(ModuleDisabledError);
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.Guild.General.Id}/messages"
            )
        ).ShouldBeFalse();
        (await database.Rows.UsesAsync()).ShouldBeEmpty();
    }

    /// <summary>With every module off, /Modules Set still posts to the mod log, which hangs on General.</summary>
    [Fact]
    public async Task EveryModuleOff_ModulesSet_IsStillLogged()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.ModLog);

        (await this.SetModuleByCommandAsync(ModuleArgument.Leveling, true)).Description.ShouldBe(
            "Leveling is now on."
        );

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} turned leveling on."
        );
    }

    /// <summary>A guild that was just added has no module rows, and every module reads as off.</summary>
    [Fact]
    public async Task NewGuild_HasNoModuleRows_AndEveryModuleIsOff()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "modules",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

        reply.Description.ShouldBe(ModuleWording.View());
        (await database.Rows.Single<long>(SettingsRows.GuildDocumentCount(this.GuildId))).ShouldBe(
            0
        );
    }

    private Task<FakeReply> SetModuleByCommandAsync(ModuleArgument module, bool enable) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "modules",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("module", module),
                SlashOption.Boolean("enable", enable)
            )
        );

    private Task<long> WaitForXpAsync(FakeUser user) =>
        GrimoireTestBot.EventuallyAsync(() => this.XpOfAsync(user), xp => xp > 0);

    private async Task<long> XpOfAsync(FakeUser user) =>
        (
            await database.Rows.EntriesAsync(this.GuildId, new UserId(user.Id), XpSql.Types.Earned)
        ).Sum(xp => xp.Xp);

    private Task<bool> MessageSavedAsync(ulong messageId) => database.Rows.IsSavedAsync(messageId);

    private async Task<List<string>> NicknamesOfAsync(FakeUser user) =>
        [
            .. (await database.Rows.DisplayNamesAsync(new UserId(user.Id)))
                .Map(row => row.DisplayName)
                .OfType<string>(),
        ];

    private async Task SeedExpiredMuteAsync(FakeUser user, ulong roleId)
    {
        await database.Rows.SeedActiveMuteAsync(
            this.GuildId,
            new UserId(user.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-10),
            9,
            new RoleId(roleId)
        );

        this._bot.SetRolesByHand(user, [.. this.Guild.GetMember(user).RoleIds, roleId]);
        await this._bot.SettleAsync();
    }

    private async Task SeedExpiredChannelLockAsync(FakeChannel channel)
    {
        await database.Rows.SeedActiveChannelLockAsync(
            this.GuildId,
            new ChannelId(channel.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-10),
            9
        );

        this.Guild.SetOverwrite(channel.Id, this.Guild.Id, 0, 0, TextLock);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(channel));
        await this._bot.SettleAsync();
    }

    private static string[] FieldNames(JsonNode embed) =>
        [.. embed["fields"]!.AsArray().Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
