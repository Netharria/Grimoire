// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Cross-checks over the moderation actions: one sin per action, a mod log that is off, and a mod log the bot
///     can't write to.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class ModerationCrossCheckTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private readonly GrimoireCoreFactory _database = database;
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await this._database.ResetDatabase();
        this._bot = await StartBotAsync(this._database);
        await this.ConfigureAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private static Task<GrimoireTestBot> StartBotAsync(
        GrimoireCoreFactory database,
        Action<FakeGuild>? configureGuild = null
    ) => GrimoireTestBot.StartAsync(database, configureGuild);

    private async Task ConfigureAsync()
    {
        await this._bot.ConfigureModerationAsync();
        var muteRole = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(muteRole);
    }

    /// <summary>One sin per action, each with its own id and type, and each id shown in its reply.</summary>
    [Fact]
    public async Task EachAction_RecordsItsOwnSin()
    {
        var replies = new[]
        {
            await this._bot.RunSlashCommandAndWaitAsync(
                "warn",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1),
                SlashOption.String("reason", "x")
            ),
            await this.MuteAsync(),
            await this._bot.RunSlashCommandAndWaitAsync(
                "kick",
                this.Guild.Admin,
                SlashOption.User("member", this.Guild.User1)
            ),
            await this._bot.RunSlashCommandAndWaitAsync(
                "ban",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1)
            ),
        };

        var sins = await this._database.Rows.SinsAsync();
        sins.Select(sin => sin.SinType)
            .ShouldBe([SinType.Warn, SinType.Mute, SinType.Kick, SinType.Ban]);
        sins.Select(sin => sin.Id).Distinct().Count().ShouldBe(4);
        replies
            .Select(reply => SinIdField(reply))
            .ShouldBe(
                sins.Select(sin => $"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**")
            );
    }

    /// <summary>With the mod log off, every action still works and nothing is posted or logged as an error.</summary>
    [Fact]
    public async Task WithTheModLogOff_ActionsStillWork_AndNothingIsPosted()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, null);

        await this._bot.RunSlashCommandAndWaitAsync(
            "warn",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.String("reason", "x")
        );
        await this.MuteAsync();
        await this._bot.RunSlashCommandAndWaitAsync(
            "kick",
            this.Guild.Admin,
            SlashOption.User("member", this.Guild.User1)
        );
        await this._bot.RunSlashCommandAndWaitAsync(
            "ban",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1)
        );
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "lock",
                this.Guild.Admin,
                SlashOption.String("duration", "2m")
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Lock");

        (await this._database.Rows.CountsAsync()).Sins.ShouldBe(4);
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A mod log the bot can't write to doesn't fail the command; the log reports it instead.</summary>
    [Fact]
    public async Task WithAModLogTheBotCantWriteTo_TheCommandStillSucceeds()
    {
        await this._bot.DisposeAsync();
        this._bot = await StartBotAsync(this._database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.KickMembersPermission
        );
        await this.ConfigureAsync();
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.Private);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "kick",
            this.Guild.Admin,
            SlashOption.User("member", this.Guild.User1)
        );

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Kick");
        this._bot.Rest.Kicked.ShouldContain(this.Guild.User1.Id);
        var failure = await GrimoireTestBot.EventuallyAsync(
            () =>
                Task.FromResult(
                    this._bot.Logs.Errors.FirstOrDefault(error =>
                        error.Contains("guild log", StringComparison.OrdinalIgnoreCase)
                    )
                ),
            error => error is not null
        );
        failure.ShouldNotBeNull("GuildLogPublisher logs the refused post");
    }

    private Task<FakeReply> MuteAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "mute",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.String("duration", "5m")
        );

    private static string SinIdField(FakeReply reply) =>
        reply.Embed!["fields"]!
            .AsArray()
            .Single(field => field!["name"]!.GetValue<string>() == "Sin Id")![
            "value"
        ]!.GetValue<string>();
}
