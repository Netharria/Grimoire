// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Net;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     The spam filter (<c>CatchSpam</c>, the message pipeline's spam step) and <c>/SpamFilter</c> Override and View.
///     Four identical messages in a row score over the threshold. The filter mutes with a System actor. The "not
///     filtered" tests also assert that no error is logged.
/// </summary>
[Collection(TestCollections.Serial)]
public sealed class SpamFilterTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        this._muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await Settings.SetMuteRole(GuildId, new ModeratorId(Guild.Owner.Id), new RoleId(this._muteRoleId)))
            .ShouldBeSaved();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     A spammer is muted for a minute, their message removed, and everyone told. One burst is one mute, however many
    ///     of its messages were still being handled.
    /// </summary>
    [Fact]
    public async Task Spam_MutesTheSpammer_DeletesTheMessage_AndLogs()
    {
        await SpamAsync(Guild.User1, Guild.General);

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path.EndsWith(
                                                                $"/members/{Guild.User1.Id}/roles/{this._muteRoleId}",
                                                                StringComparison.Ordinal));
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path.StartsWith(
                                                                $"channels/{Guild.General.Id}/messages/",
                                                                StringComparison.Ordinal));
        await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Mute");
        await this._bot.SettleAsync();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.ToListAsync(TestContext.Current.CancellationToken)).ShouldHaveSingleItem()
            .Actor.ShouldBe(new ModerationActor.System());
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    /// <summary>
    ///     A failed delete of the spam, as without Manage Messages or when PluralKit got there first, still leaves the
    ///     member their DM and the mods their log.
    /// </summary>
    [Fact]
    public async Task Spam_WhoseMessageCannotBeDeleted_IsStillLoggedAndTold()
    {
        this._bot.Rest.On(HttpMethod.Delete, @"channels/\d+/messages/\d+",
            _ => FakeDiscordRest.Error(HttpStatusCode.NotFound, 10008, "Unknown Message"));

        await SpamAsync(Guild.User1, Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Mute");
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                            && request.Path ==
                                                            $"channels/{Guild.User1.Id + 1000}/messages");
    }

    /// <summary>
    ///     Attachments cost the same however many there are: two quick messages of ten images each are not spam.
    /// </summary>
    [Fact]
    public async Task ImagesSharedTogether_AreNotSpam()
    {
        var images = Enumerable.Range(1, 10).Select(i => $"photo{i}.png").ToArray();

        for (var i = 0; i < 2; i++)
        {
            this._bot.SendMessage(Guild.User1, Guild.General, $"holiday pictures {i}", images);
            await Task.Delay(TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        }

        await ShouldNotBeFilteredAsync();
    }

    /// <summary>With the AntiSpam module off, the filter leaves everyone alone.</summary>
    [Fact]
    public async Task Spam_WithAntiSpamDisabled_IsIgnored()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, false);

        await SpamAsync(Guild.User1, Guild.General);

        await ShouldNotBeFilteredAsync();
    }

    /// <summary>A few ordinary messages stay under the threshold.</summary>
    [Fact]
    public async Task OrdinaryMessages_AreNotFiltered()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        this._bot.SendMessage(Guild.User1, Guild.General, "how is everyone");

        await ShouldNotBeFilteredAsync();
    }

    /// <summary>Members with Manage Channels, and the owner, are never filtered.</summary>
    [Theory]
    [InlineData("admin")]
    [InlineData("owner")]
    public async Task Staff_AreNeverFiltered(string who)
    {
        await SpamAsync(who == "admin" ? Guild.Admin : Guild.Owner, Guild.General);

        await ShouldNotBeFilteredAsync();
    }

    /// <summary>A Never override on a channel, or on a thread's parent, turns the filter off there.</summary>
    [Theory]
    [InlineData("channel")]
    [InlineData("parent")]
    public async Task NeverOverride_TurnsTheFilterOff(string where)
    {
        var overridden = where == "channel" ? Guild.General : Guild.Forum;
        (await Settings.SetSpamFilterOverrideAsync(new ChannelId(overridden.Id), GuildId,
            new ModeratorId(Guild.Owner.Id), SpamFilterOverrideOption.NeverFilter,
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        await SpamAsync(Guild.User1, where == "channel" ? Guild.General : Guild.ForumPost);

        await ShouldNotBeFilteredAsync();
    }

    /// <summary>
    ///     With Moderation off, or no mute role, there's nothing to mute with: nobody is muted, but the spam is deleted
    ///     and the mod log says why.
    /// </summary>
    [Theory]
    [InlineData("moderation off", "the Moderation module is off.")]
    [InlineData("no mute role", "no mute role is set. Use `/Mutes Create` or `/Mutes Set`.")]
    public async Task WithoutAMuteRole_TheSpamIsDeleted_AndTheModLogSaysWhy(string situation, string why)
    {
        if (situation == "moderation off")
            await this._bot.SetModuleAsync(Module.Moderation, false);
        else
            (await Settings.DisableMuteRole(GuildId, new ModeratorId(Guild.Owner.Id),
                TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        await SpamAsync(Guild.User1, Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"Deleted spam from {Guild.User1.Mention} in {Guild.General.Mention}. Nobody was muted: {why}");
        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path.StartsWith(
                                                                $"channels/{Guild.General.Id}/messages/",
                                                                StringComparison.Ordinal));
        await ShouldNotBeFilteredAsync();
    }

    /// <summary>System messages ("X pinned a message") carry the member as author, but aren't scored.</summary>
    [Fact]
    public async Task SystemMessages_AreNotScored()
    {
        for (var i = 0; i < 8; i++)
            this._bot.SendSystemMessage(Guild.User1, Guild.General, 6);

        await ShouldNotBeFilteredAsync();
        this._bot.Rest.Requests.ShouldNotContain(request => request.Method == HttpMethod.Delete);
    }

    /// <summary>
    ///     The spam's delete is logged with the bot as the deleter, with no audit-log read, through the handoff, as the
    ///     thread lock's is.
    /// </summary>
    [Fact]
    public async Task TheSpamsDelete_IsLoggedWithTheBotAsTheDeleter()
    {
        await this._bot.ConfigureMessageLogAsync();
        (await Settings.SetLogChannelSetting(GuildLogType.MessageDeleted, GuildId,
            new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id),
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        await SpamAsync(Guild.User1, Guild.General);
        var delete = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                                         && request.Path.StartsWith(
                                                                             $"channels/{Guild.General.Id}/messages/",
                                                                             StringComparison.Ordinal));
        var messageId = ulong.Parse(delete.Path.Split('/')[^1], CultureInfo.InvariantCulture);
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId),
                TestContext.Current.CancellationToken);
        }, saved => saved)).ShouldBeTrue();
        this._bot.DeleteMessage(messageId, Guild.General);

        var log = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>()?.StartsWith("Message deleted", StringComparison.Ordinal) ==
            true);
        log["fields"]!.AsArray().ShouldContain(field => field!["name"]!.GetValue<string>() == "Deleted By"
                                                        && field["value"]!.GetValue<string>()
                                                            .EndsWith("(spam)", StringComparison.Ordinal));
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path.Contains("audit-logs", StringComparison.Ordinal));
    }

    /// <summary>Always and Never are stored and confirmed, and View lists them.</summary>
    [Fact]
    public async Task Override_StoresTheSetting_AndViewListsIt()
    {
        (await OverrideAsync(SpamFilterOverrideSetting.Never, Guild.General)).Description
            .ShouldBe(
                $"Will now never filter spam messages from {Guild.General.Mention} and its sub channels/threads.");
        (await OverrideAsync(SpamFilterOverrideSetting.Always, Guild.Forum)).Description
            .ShouldBe($"Will now always filter spam messages from {Guild.Forum.Mention} and its sub channels/threads.");

        var view = await this._bot.RunSlashCommandAndWaitAsync("spam_filter", Guild.Admin,
            SlashOption.Subcommand("view"));

        view.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Spam Filter Override Settings");
        view.Description.ShouldNotBeNull().ShouldContain($"{Guild.General.Mention} - Never Filter");
        view.Description.ShouldContain($"{Guild.Forum.Mention} - Always Filter");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Inherit clears an override, and says so.</summary>
    [Fact]
    public async Task Override_Inherit_ClearsTheOverrideAndSaysSo()
    {
        await OverrideAsync(SpamFilterOverrideSetting.Never, Guild.General);

        (await OverrideAsync(SpamFilterOverrideSetting.Inherit, Guild.General)).Description
            .ShouldNotBeNull().ShouldContain(Guild.General.Mention);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A thread can be overridden too. The filter honours it, and the reply promises it.</summary>
    [Fact]
    public async Task Override_OfAThread_IsAccepted()
        => (await OverrideAsync(SpamFilterOverrideSetting.Never, Guild.PublicThread)).Description
            .ShouldBe(
                $"Will now never filter spam messages from {Guild.PublicThread.Mention} and its sub channels/threads.");

    /// <summary>Override and View both need Manage Channels.</summary>
    [Theory]
    [InlineData("override")]
    [InlineData("view")]
    public async Task SpamFilter_NeedsManageChannels(string subcommand)
    {
        var options = subcommand == "view"
            ? SlashOption.Subcommand("view")
            : SlashOption.Subcommand("override", SlashOption.Enum("option", SpamFilterOverrideSetting.Never));

        (await this._bot.RunSlashCommandAndWaitAsync("spam_filter", Guild.Moderator, options)).Description
            .ShouldBe("You do not have the required permissions to use this command.");
    }

    private Task<FakeReply> OverrideAsync(SpamFilterOverrideSetting setting, FakeChannel channel)
        => this._bot.RunSlashCommandAndWaitAsync("spam_filter", Guild.Admin,
            SlashOption.Subcommand("override", SlashOption.Enum("option", setting),
                SlashOption.Channel("channel", channel)));

    /// <summary>Six identical messages in a row, well over the threshold.</summary>
    private async Task SpamAsync(FakeUser user, FakeChannel channel)
    {
        for (var i = 0; i < 6; i++)
        {
            this._bot.SendMessage(user, channel, "buy cheap gold now");
            await Task.Delay(TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        }
    }

    private async Task ShouldNotBeFilteredAsync()
    {
        await this._bot.SettleAsync();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        this._bot.Rest.Requests.Count(request =>
                request.Method == HttpMethod.Put && request.Path.Contains("/roles/", StringComparison.Ordinal))
            .ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty("a flagged message currently logs an error (KI-31)");
    }
}
