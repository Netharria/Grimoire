// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/SpamFilter Override</c> and <c>/SpamFilter View</c>, the cases <c>SpamFilterTests</c> leaves out. The
///     filter itself is in <c>SpamFilterTests</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class SpamFilterOverrideTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>With no channel, the override is for the channel the command ran in. The reply is public.</summary>
    [Fact]
    public async Task Override_WithNoChannel_IsForTheCurrentChannel()
    {
        var channel = this.Guild.Announcements;

        var reply = await this._bot.RunSlashCommandAndWaitAsync(channel, "spam_filter", this.Guild.Admin,
            SlashOption.Subcommand("override", SlashOption.Enum("option", SpamFilterOverrideSetting.Never)));

        reply.Description.ShouldBe($"Will now never filter spam messages from {channel.Mention} and its sub channels/threads.");
        reply.IsEphemeral.ShouldBeFalse();
        var row = (await this.RowsAsync()).ShouldHaveSingleItem();
        row.ChannelId.ShouldBe(new ChannelId(channel.Id));
        row.ChannelOption.ShouldBe(SpamFilterOverrideOption.NeverFilter);
        row.SetBy.ShouldBe(new ModeratorId(this.Guild.Admin.Id));
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A category can be overridden. Whether its channels follow it is in <c>SpamEventsTests</c>.</summary>
    [Fact]
    public async Task Override_OfACategory_IsAccepted()
    {
        (await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.Category)).Description
            .ShouldBe($"Will now never filter spam messages from {this.Guild.Category.Mention} and its sub channels/threads.");

        (await this.RowsAsync()).ShouldHaveSingleItem().ChannelId.ShouldBe(new ChannelId(this.Guild.Category.Id));
    }

    /// <summary>Setting the value a channel already has replies as a change does, and stores nothing new.</summary>
    [Fact]
    public async Task Override_ToTheValueItAlreadyHas_RepliesTheSame_AndStoresNoNewRow()
    {
        var first = await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);

        var second = await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);

        second.Description.ShouldNotBeNull().ShouldBe(first.Description);
        second.IsEphemeral.ShouldBeFalse();
        (await this.RowsAsync()).ShouldHaveSingleItem();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Inherit on a channel that has no override is already the case, so no row is stored.</summary>
    [Fact]
    public async Task Override_Inherit_OnAChannelWithNoOverride_StoresNoRow()
    {
        (await this.OverrideAsync(SpamFilterOverrideSetting.Inherit, this.Guild.General)).Description
            .ShouldBe($"{this.Guild.General.Mention} and its sub channels/threads will now follow the parent channel's spam filter setting.");

        (await this.RowsAsync()).ShouldBeEmpty();
    }

    /// <summary>Manage Channels is enough. Manage Guild is not needed.</summary>
    [Fact]
    public async Task Override_ByAMemberWithManageChannelsOnly_IsAllowed()
    {
        var channelManager = this._bot.Rest.CreateRole("Channel Manager", FakeGuild.ManageChannelsPermission);
        this.Guild.SetRoles(this.Guild.User1, channelManager);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("spam_filter", this.Guild.User1,
            SlashOption.Subcommand("override", SlashOption.Enum("option", SpamFilterOverrideSetting.Always),
                SlashOption.Channel("channel", this.Guild.General)));

        reply.Description.ShouldBe($"Will now always filter spam messages from {this.Guild.General.Mention} and its sub channels/threads.");
        var row = (await this.RowsAsync()).ShouldHaveSingleItem();
        row.ChannelOption.ShouldBe(SpamFilterOverrideOption.AlwaysFilter);
        row.SetBy.ShouldBe(new ModeratorId(this.Guild.User1.Id));
    }

    /// <summary>
    ///     With AntiSpam off, Override is refused the way other module commands are, and nothing is saved.
    /// </summary>
    [Theory]
    [InlineData(SpamFilterOverrideSetting.Never)]
    [InlineData(SpamFilterOverrideSetting.Always)]
    public async Task Override_WithAntiSpamDisabled_IsRefused(SpamFilterOverrideSetting setting)
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, false);

        (await this.OverrideAsync(setting, this.Guild.General)).Description
            .ShouldBe("This module is disabled in this server.");

        (await this.RowsAsync()).ShouldBeEmpty();
    }

    /// <summary>Override posts to the mod log, as every other settings change that saves does.</summary>
    [Fact]
    public async Task Override_PostsToTheModLog()
    {
        await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} set the spam filter override of {this.Guild.General.Mention} to Never.");
    }

    /// <summary>
    ///     The bot doesn't need to see the channel: Override makes no Discord call for it. The bot runs without
    ///     Administrator, so <c>#private</c>'s deny of View Channel applies to it.
    /// </summary>
    [Fact]
    public async Task Override_OfAChannelTheBotCannotSee_IsAccepted()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database,
            guild => guild.BotPermissions = FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);

        (await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.Private)).Description
            .ShouldBe($"Will now never filter spam messages from {this.Guild.Private.Mention} and its sub channels/threads.");

        (await this.RowsAsync()).ShouldHaveSingleItem().ChannelId.ShouldBe(new ChannelId(this.Guild.Private.Id));
    }

    /// <summary>With no overrides, View says "None", as other views do.</summary>
    [Fact]
    public async Task View_WithNoOverrides_SaysNone()
    {
        var view = await this.ViewAsync();

        view.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Spam Filter Override Settings");
        view.Description.ShouldNotBeNull().ShouldContain("None");
    }

    /// <summary>A channel set back to Inherit isn't listed; another override is still listed.</summary>
    [Fact]
    public async Task View_LeavesOutAChannelSetBackToInherit()
    {
        await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);
        await this.OverrideAsync(SpamFilterOverrideSetting.Always, this.Guild.Forum);
        await this.OverrideAsync(SpamFilterOverrideSetting.Inherit, this.Guild.General);

        var description = (await this.ViewAsync()).Description.ShouldNotBeNull();

        description.ShouldContain($"{this.Guild.Forum.Mention} - Always Filter");
        description.ShouldNotContain(this.Guild.General.Mention);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     An override on a channel deleted while the spam filter was off is left out of View, but its row stays.
    /// </summary>
    [Fact]
    public async Task View_LeavesOutADeletedChannel_ButKeepsItsRow()
    {
        await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.Announcements);
        await this.OverrideAsync(SpamFilterOverrideSetting.Always, this.Guild.Forum);
        (await this.ViewAsync()).Description.ShouldNotBeNull().ShouldContain($"{this.Guild.Announcements.Mention} - Never Filter");

        await this._bot.DeleteChannelWhileOffAsync(this.Guild.Announcements, Module.AntiSpam);

        var description = (await this.ViewAsync()).Description.ShouldNotBeNull();
        description.ShouldContain($"{this.Guild.Forum.Mention} - Always Filter");
        description.ShouldNotContain(this.Guild.Announcements.Mention);
        (await this.RowsAsync()).ShouldContain(row => row.ChannelId == new ChannelId(this.Guild.Announcements.Id));
    }

    /// <summary>
    ///     The module check covers the whole command group, so View is refused with AntiSpam off too, as the Log and
    ///     Ignore views are with their modules off.
    /// </summary>
    [Fact]
    public async Task View_WithAntiSpamDisabled_IsRefused()
    {
        await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);
        await this._bot.SetModuleAsync(Module.AntiSpam, false);

        (await this.ViewAsync()).Description.ShouldBe("This module is disabled in this server.");
    }

    /// <summary>One guild's overrides are not listed in another guild.</summary>
    [Fact]
    public async Task View_InAnotherGuild_DoesNotListThisGuildsOverrides()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        var second = this._bot.SecondGuild!;
        await this._bot.SetModuleAsync(Module.AntiSpam, true, second);
        await this.OverrideAsync(SpamFilterOverrideSetting.Never, this.Guild.General);
        await this._bot.RunSlashCommandAndWaitAsync(second.General, "spam_filter", second.Admin,
            SlashOption.Subcommand("override", SlashOption.Enum("option", SpamFilterOverrideSetting.Always),
                SlashOption.Channel("channel", second.General)));

        var secondView = await this._bot.RunSlashCommandAndWaitAsync(second.General, "spam_filter", second.Admin,
            SlashOption.Subcommand("view"));
        var firstView = await this.ViewAsync();

        secondView.Description.ShouldNotBeNull().ShouldContain($"{second.General.Mention} - Always Filter");
        secondView.Description.ShouldNotContain(this.Guild.General.Mention);
        firstView.Description.ShouldNotBeNull().ShouldContain($"{this.Guild.General.Mention} - Never Filter");
        firstView.Description.ShouldNotContain(second.General.Mention);
    }

    private Task<FakeReply> OverrideAsync(SpamFilterOverrideSetting setting, FakeChannel channel)
        => this._bot.RunSlashCommandAndWaitAsync("spam_filter", this.Guild.Admin,
            SlashOption.Subcommand("override", SlashOption.Enum("option", setting), SlashOption.Channel("channel", channel)));

    private Task<FakeReply> ViewAsync()
        => this._bot.RunSlashCommandAndWaitAsync("spam_filter", this.Guild.Admin, SlashOption.Subcommand("view"));

    private sealed record OverrideRow(ChannelId ChannelId, SpamFilterOverrideOption ChannelOption, ModeratorId SetBy);

    /// <summary>
    ///     The overrides in the guild's stored document, read past the cache, each with who wrote that version.
    /// </summary>
    private async Task<List<OverrideRow>> RowsAsync()
    {
        await using var settingsContext = database.CreateSettingsDbContext();
        if (await SettingsRows.LatestDocument(settingsContext, new GuildId(this.Guild.Id), SettingsDocument.SpamFilterOverrides,
                TestContext.Current.CancellationToken) is not { } latest)
            return [];
        return SettingsJson.Parse<SpamFilterOverrides>(latest.Value).Channels.Pairs
            .Select(pair => new OverrideRow(pair.Key, pair.Value, latest.SetBy)).ToList();
    }
}
