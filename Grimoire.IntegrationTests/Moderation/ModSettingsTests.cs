// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.ModSettings;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary><c>/ModSettings</c> View, AutoPardon and PublicBanLog.</summary>
[Collection(TestCollections.Moderation)]
public sealed class ModSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task View_OnAFreshGuild_ShowsTheDefaults_Ephemerally()
    {
        var reply = await this.ModSettingsAsync(this.Guild.Admin, SlashOption.Subcommand("view"));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Moderation settings");
        reply.Description.ShouldBe(
            "**Module Enabled:** True\n**Auto pardon after:** 30 years\n**Public ban log:** Off\n**Mute role:** Off"
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task View_ShowsTheConfiguredValues()
    {
        await this._bot.UpdateSettingAsync<ModerationConfig>(config =>
            config with
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(60)),
            }
        );
        await this._bot.SetLogChannelAsync(GuildLogType.PublicModeration, this.Guild.General);

        (
            await this.ModSettingsAsync(this.Guild.Admin, SlashOption.Subcommand("view"))
        ).Description.ShouldBe(
            $"**Module Enabled:** True\n**Auto pardon after:** 2 months\n**Public ban log:** {this.Guild.General.Mention}\n"
                + "**Mute role:** Off"
        );
    }

    /// <summary>Each unit converts to days, and the change is logged.</summary>
    [Theory]
    [InlineData(PardonUnit.Days, 10, 10)]
    [InlineData(PardonUnit.Months, 3, 90)]
    [InlineData(PardonUnit.Years, 2, 730)]
    public async Task AutoPardon_StoresTheDuration_AndLogsIt(PardonUnit unit, int amount, int days)
    {
        var length = $"{amount} {unit.ToString().ToLowerInvariant()}";
        (await this.AutoPardonAsync(unit, amount)).Description.ShouldBe(
            $"Sins are now pardoned automatically after {length}."
        );

        (await this._bot.ReadSettingAsync<ModerationConfig>()).AutoPardon.Length.ShouldBe(
            TimeSpan.FromDays(days)
        );
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} set auto pardon to {length}."
        );
    }

    /// <summary>Zero resets to the 30-year default.</summary>
    [Fact]
    public async Task AutoPardon_OfZero_FallsBackToTheDefault()
    {
        await this.AutoPardonAsync(PardonUnit.Days, 5);

        (await this.AutoPardonAsync(PardonUnit.Days, 0)).Description.ShouldBe(
            "Auto pardon is back to its default, 30 years."
        );

        (await this._bot.ReadSettingAsync<ModerationConfig>()).AutoPardon.Length.ShouldBe(
            TimeSpan.FromDays(10950)
        );
    }

    [Fact]
    public async Task AutoPardon_TooLongToRepresent_IsRefusedClearly()
    {
        var reply = await this.AutoPardonAsync(PardonUnit.Years, 1_000_000);

        reply.Description.ShouldBe("Auto pardon can't be longer than 100 years.");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task PublicBanLog_SetAndOff_StoreAndLogTheChange()
    {
        var set = await this.PublicBanLogAsync(ChannelOption.SelectChannel, this.Guild.General);
        set.IsEphemeral.ShouldBeFalse();
        set.Description.ShouldBe($"Updated the public ban log to {this.Guild.General.Mention}");
        (await this.BanLogSettingAsync()).ShouldBe(this.Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the public ban log to {this.Guild.General.Mention}."
        );

        (await this.PublicBanLogAsync(ChannelOption.Off)).Description.ShouldBe(
            "Disabled the public ban log."
        );
        (await this.BanLogSettingAsync()).ShouldBeNull();
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} disabled the public ban log."
        );
    }

    [Fact]
    public async Task PublicBanLog_WhereTheBotCannotSend_IsRefused()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureModerationAsync();

        (
            await this.PublicBanLogAsync(ChannelOption.SelectChannel, this.Guild.Private)
        ).Description.ShouldBe(
            $"{this.Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await this.BanLogSettingAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task PublicBanLog_SelectChannelWithoutAChannel_IsRejected()
    {
        (await this.PublicBanLogAsync(ChannelOption.SelectChannel)).Description.ShouldBe(
            "Select a channel when using the Select Channel option."
        );
        (await this.BanLogSettingAsync()).ShouldBeNull();
    }

    [Theory]
    [InlineData("view")]
    [InlineData("auto_pardon")]
    [InlineData("public_ban_log")]
    public async Task ModSettings_NeedsManageGuild(string subcommand)
    {
        var options = subcommand switch
        {
            "auto_pardon" => SlashOption.Subcommand(
                subcommand,
                SlashOption.Enum("duration_type", PardonUnit.Days),
                SlashOption.Integer("duration_amount", 5)
            ),
            "public_ban_log" => SlashOption.Subcommand(
                subcommand,
                SlashOption.Enum("option", ChannelOption.Off)
            ),
            _ => SlashOption.Subcommand(subcommand),
        };

        (await this.ModSettingsAsync(this.Guild.Moderator, options)).Description.ShouldBe(
            "You do not have the required permissions to use this command."
        );
    }

    /// <summary>With the module off, View still runs and says so; changing a setting is refused.</summary>
    [Fact]
    public async Task ModSettings_WithModerationDisabled_ViewShowsIt_AndChangesAreRefused()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        (
            await this.ModSettingsAsync(this.Guild.Admin, SlashOption.Subcommand("view"))
        ).Description.ShouldBe(
            "**Module Enabled:** False\n**Auto pardon after:** 30 years\n**Public ban log:** Off\n**Mute role:** Off"
        );
        (await this.AutoPardonAsync(PardonUnit.Days, 5)).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (
            await this.ModSettingsAsync(
                this.Guild.Admin,
                SlashOption.Subcommand(
                    "public_ban_log",
                    SlashOption.Enum("option", ChannelOption.CurrentChannel)
                )
            )
        ).Description.ShouldBe("This module is disabled in this server.");
    }

    /// <summary>The duration type's description names days, months and years, its choices.</summary>
    [Fact]
    public void AutoPardon_DescribesItsUnitsCorrectly() =>
        this._bot.Rest.RegisteredCommands["mod_settings"]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "auto_pardon")!["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "duration_type")![
            "description"
        ]!
            .GetValue<string>()
            .ShouldBe("Select whether the duration will be in days, months or years");

    private Task<FakeReply> ModSettingsAsync(FakeUser user, SlashOption subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync("mod_settings", user, subcommand);

    private Task<FakeReply> AutoPardonAsync(PardonUnit unit, int amount) =>
        this.ModSettingsAsync(
            this.Guild.Admin,
            SlashOption.Subcommand(
                "auto_pardon",
                SlashOption.Enum("duration_type", unit),
                SlashOption.Integer("duration_amount", amount)
            )
        );

    private Task<FakeReply> PublicBanLogAsync(ChannelOption option, FakeChannel? channel = null) =>
        this.ModSettingsAsync(
            this.Guild.Admin,
            SlashOption.Subcommand(
                "public_ban_log",
                channel is null
                    ? [SlashOption.Enum("option", option)]
                    : [SlashOption.Enum("option", option), SlashOption.Channel("channel", channel)]
            )
        );

    private async Task<ulong?> BanLogSettingAsync() =>
        (
            await this._bot.Settings.LogChannelAsync(GuildLogType.PublicModeration, this.GuildId)
        ).Match(channel => (ulong?)channel.Value, () => null);
}
