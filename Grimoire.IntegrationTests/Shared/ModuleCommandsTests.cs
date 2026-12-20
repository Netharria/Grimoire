// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;
using ModuleArgument = Grimoire.Features.Shared.Modules.ModuleChoice;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     <c>/Modules View</c> and <c>/Modules Set</c>.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class ModuleCommandsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    /// <summary>Module names as strings, for the theory data.</summary>
    public static TheoryData<string> EveryModule
        => ["Leveling", "UserLog", "Moderation", "MessageLog", "Commands", "AntiSpam"];

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Six modules are listed, privately, and General, which is always on, is not.</summary>
    [Fact]
    public async Task View_ListsEachToggleableModuleWithItsState()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Admin, SlashOption.Subcommand("view"));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Modules");
        reply.Description.ShouldBe(ModuleWording.View(ModuleArgument.Moderation));
        this._bot.Logs.Errors.ShouldBeEmpty();
        this._bot.Rest.Unhandled.ShouldBeEmpty();
    }

    /// <summary>
    ///     The reply, the stored state and who set it, and the mod-log line. The mod log is
    ///     gated on the always-on General module, so disabling Moderation is still logged.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryModule))]
    public async Task Set_TogglesTheModule_RecordsWhoDidIt_AndLogsIt(string moduleName)
    {
        var module = Enum.Parse<ModuleArgument>(moduleName);
        await this._bot.SetModuleAsync(Enum.Parse<Module>(moduleName), false);
        (await SetAsync(module, true)).Description.ShouldBe(ModuleWording.Turned(module, true));
        (await StoredStateAsync(module)).ShouldBe((true, Guild.Admin.Id));
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>() == ModuleWording.Logged(Guild.Admin, module, true));

        (await SetAsync(module, false)).Description.ShouldBe(ModuleWording.Turned(module, false));
        (await StoredStateAsync(module)).ShouldBe((false, Guild.Admin.Id));
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>() == ModuleWording.Logged(Guild.Admin, module, false));
    }

    /// <summary>Setting the current state again says it's already so, and isn't logged again.</summary>
    [Fact]
    public async Task Set_ToTheCurrentState_SaysSo_AndDoesNotLogAgain()
    {
        (await SetAsync(ModuleArgument.Leveling, true)).Description.ShouldBe("Leveling is now on.");
        (await SetAsync(ModuleArgument.Leveling, true)).Description.ShouldBe("Leveling is already on.");

        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(this._bot.IsModLogPost).ShouldBe(1);
        (await StoredStateAsync(ModuleArgument.Leveling)).Enabled.ShouldBeTrue();
    }

    /// <summary>The settings cache is invalidated on write, so View shows the change at once.</summary>
    [Theory]
    [MemberData(nameof(EveryModule))]
    public async Task View_RightAfterSet_ShowsTheNewState(string moduleName)
    {
        var module = Enum.Parse<ModuleArgument>(moduleName);
        await SetAsync(module, module != ModuleArgument.Moderation);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Admin, SlashOption.Subcommand("view"));

        reply.Description.ShouldNotBeNull()
            .ShouldContain(ModuleWording.Line(module, module != ModuleArgument.Moderation));
    }

    /// <summary>With no mod-log channel set, Set still works and nothing is posted or logged as an error.</summary>
    [Fact]
    public async Task Set_WithNoModLogChannel_WorksQuietly()
    {
        (await this._bot.Services.GetRequiredService<SettingsModule>()
                .SetLogChannelSetting(GuildLogType.Moderation, new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id),
                    null, TestContext.Current.CancellationToken))
            .ShouldBeSaved();

        (await SetAsync(ModuleArgument.Leveling, true)).Description.ShouldBe("Leveling is now on.");

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Set_ByAModeratorWithoutManageGuild_IsDenied_AndChangesNothing()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Moderator,
            SetOptions(ModuleArgument.Leveling, true));

        reply.Description.ShouldBe("You do not have the required permissions to use this command.");
        (await StoredStateAsync(ModuleArgument.Leveling)).Enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task DisabledMessageLog_SavesNoMessages_AndEnablingItStartsSaving()
    {
        var ignored = this._bot.SendMessage(Guild.User1, Guild.General, "while disabled");
        (await this._bot.AfterSettlingAsync(() => MessageSavedAsync(ignored))).ShouldBeFalse();

        await SetAsync(ModuleArgument.MessageLog, true);

        var saved = this._bot.SendMessage(Guild.User1, Guild.General, "while enabled");
        (await WaitForMessageSavedAsync(saved)).ShouldBeTrue();
    }

    private static SlashOption SetOptions(ModuleArgument module, bool enable)
        => SlashOption.Subcommand("set", SlashOption.Enum("module", module), SlashOption.Boolean("enable", enable));

    private Task<FakeReply> SetAsync(ModuleArgument module, bool enable)
        => this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Admin, SetOptions(module, enable));

    /// <summary>The newest stored setting for the module: whether it is on, and who set it.</summary>
    private async Task<(bool Enabled, ulong SetBy)> StoredStateAsync(ModuleArgument module)
    {
        await using var dbContext = database.CreateSettingsDbContext();
        var latest = await SettingsRows.LatestDocument(dbContext, new GuildId(Guild.Id), SettingsDocument.Modules,
            TestContext.Current.CancellationToken);
        return latest is null
            ? (false, 0)
            : (SettingsJson.Parse<ModuleStates>(latest.Value).IsEnabled(Enum.Parse<Module>(module.ToString())),
                latest.SetBy.Value);
    }

    private Task<bool> WaitForMessageSavedAsync(ulong messageId)
        => GrimoireTestBot.EventuallyAsync(() => MessageSavedAsync(messageId), saved => saved);

    private async Task<bool> MessageSavedAsync(ulong messageId)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
    }
}
