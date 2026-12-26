// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics Fix</c> on the fake Discord, which refuses overwrites as Discord does. The plan, the steps and
///     the wording are unit tested in <c>Features/Moderation/Diagnostics/</c>; these tests cover the writes Discord
///     receives, the reply, its file and the mod log.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class DiagnosticsFixTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string FixFile = "diagnostics-fix.md";
    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong ManageMessages = 1UL << 13;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong AttachFiles = 1UL << 15;
    private const ulong TextLock =
        SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;

    /// <summary>
    ///     A bot that isn't an Administrator but holds every permission Fix writes, with Manage Roles and Manage
    ///     Channels.
    /// </summary>
    private const ulong FullBot =
        FakeGuild.ViewChannelPermission
        | FakeGuild.EmbedLinksPermission
        | TextLock
        | ManageMessages
        | Connect
        | Speak
        | FakeGuild.ManageRolesPermission
        | FakeGuild.ManageChannelsPermission;

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync() => await database.ResetDatabase();

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Fix gives the bot its overwrite, then denies the mute role, channel by channel; shows its steps; replies
    ///     privately with the report; and logs what it changed.
    /// </summary>
    [Fact]
    public async Task Fix_DeniesTheMuteRole_AndGivesTheBotItsOverwrite_ThenReportsPrivately()
    {
        await this.StartAsync();
        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("fix")
        );

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(FixFile)
        );

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Diagnostics fix");
        var puts = this.OverwritePuts(this.Guild.General.Id);
        puts.ShouldBe([
            $"channels/{this.Guild.General.Id}/permissions/{this.Guild.Bot.Id}",
            $"channels/{this.Guild.General.Id}/permissions/{this._muteRoleId}",
        ]);
        (
            (this.Guild.OverwriteOf(this.Guild.General.Id, this._muteRoleId)?.Deny ?? 0) & TextLock
        ).ShouldBe(TextLock);
        var steps = this
            ._bot.Rest.Requests.Where(interaction.IsOriginalResponseEdit)
            .Select(edit => edit.Json!["embeds"]![0]!["description"]!.GetValue<string>())
            .ToList();
        steps[0].ShouldBe("Step 1 of 3: reading this server's settings, channels and roles…");
        steps.ShouldContain(step =>
            step.StartsWith("Step 2 of 3: updating ", StringComparison.Ordinal)
        );
        steps.ShouldContain("Step 3 of 3: checking again…");
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]
                ?.GetValue<string>()
                ?.StartsWith(
                    $"<@{this.Guild.Admin.Id}> ran `/Diagnostics Fix`: updated ",
                    StringComparison.Ordinal
                ) == true
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An existing mute overwrite gets the missing denies and keeps its other bits; the report lists only those added.</summary>
    [Fact]
    public async Task Fix_FixesExistingOverwrites_AndKeepsUnrelatedBits()
    {
        await this.StartAsync(guild =>
            guild.SetOverwrite(guild.General.Id, this._muteRoleId, 0, AttachFiles, SendMessages)
        );

        var report = await this.FixAsync();

        this.Guild.OverwriteOf(this.Guild.General.Id, this._muteRoleId)
            .ShouldBe((AttachFiles, TextLock));
        report.ShouldContain(
            "- #general: Muted: deny **Add Reactions**, **Send Text-to-Speech Messages** and "
                + "**Send Messages in Threads**\n"
        );
    }

    /// <summary>
    ///     A category and the channels synced with it get the same values, category first, so they stay synced; the
    ///     report lists the synced channels under the category's change.
    /// </summary>
    [Fact]
    public async Task Fix_ChangesACategoryAndItsSyncedChannelsAlike_SoTheyStaySynced()
    {
        await this.StartAsync(guild =>
        {
            guild.SetParent(guild.General, guild.Category);
            guild.SetParent(guild.ModLog, guild.Category);
        });
        FakeChannel[] synced = [this.Guild.General, this.Guild.ModLog];

        var report = await this.FixAsync();

        report.ShouldContain(
            $"- #{this.Guild.Category.Name} (category): Muted: deny **Add Reactions**, **Send Messages**, "
                + "**Send Text-to-Speech Messages**, **Connect**, **Speak** and **Send Messages in Threads**\n"
                + "  - Synced, same change: #general, #modlog\n"
        );

        var order = this
            ._bot.Rest.Requests.Where(request =>
                request.Method == HttpMethod.Put
                && request.Path.EndsWith(
                    $"/permissions/{this._muteRoleId}",
                    StringComparison.Ordinal
                )
            )
            .Select(request => request.Path)
            .ToList();
        order
            .IndexOf($"channels/{this.Guild.Category.Id}/permissions/{this._muteRoleId}")
            .ShouldBeLessThan(
                order.IndexOf($"channels/{synced[0].Id}/permissions/{this._muteRoleId}")
            );
        foreach (var channel in synced)
            this.Guild.OverwriteOf(channel.Id, this._muteRoleId)
                .ShouldBe(
                    this.Guild.OverwriteOf(this.Guild.Category.Id, this._muteRoleId),
                    channel.Name
                );
    }

    /// <summary>A role allowed to post isn't touched: Fix lists it for a person to decide.</summary>
    [Fact]
    public async Task Fix_LeavesARoleAllowInPlace_AndListsItByHand()
    {
        await this.StartAsync(guild =>
            guild.SetOverwrite(
                guild.General.Id,
                guild.HigherRoleId,
                0,
                FakeGuild.ViewChannelPermission | SendMessages,
                0
            )
        );

        var report = await this.FixAsync();

        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.HigherRoleId)
            .ShouldBe((FakeGuild.ViewChannelPermission | SendMessages, 0UL));
        report.ShouldContain("## Still to do\n\n");
        report.ShouldContain("**Roles can still post while muted** (1 channel)\n\n");
    }

    /// <summary>A bit the bot doesn't hold in the server isn't written; the report asks for it in the server.</summary>
    [Fact]
    public async Task Fix_LeavesOutABitTheBotDoesntHold_AndAsksForItInTheServer()
    {
        await this.StartAsync(botPermissions: FullBot & ~SendTtsMessages);

        var report = await this.FixAsync();

        (
            (this.Guild.OverwriteOf(this.Guild.General.Id, this._muteRoleId)?.Deny ?? 0)
            & SendTtsMessages
        ).ShouldBe(0UL);
        (
            (this.Guild.OverwriteOf(this.Guild.General.Id, this._muteRoleId)?.Deny ?? 0)
            & SendMessages
        ).ShouldBe(SendMessages);
        report.ShouldContain("### Permissions my role is missing");
        report.ShouldContain("**Send Text-to-Speech Messages**");
        report.ShouldNotContain("## What I couldn't change");
    }

    /// <summary>The report is private, so run as text it only reacts 🔒.</summary>
    [Fact]
    public async Task Fix_AsText_ReactsWithALock()
    {
        await this.StartAsync();

        var messageId = this._bot.SendMessage(
            this.Guild.Admin,
            this.Guild.General,
            "!diagnostics fix"
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"channels/{this.Guild.General.Id}/messages/{messageId}/reactions/🔒/@me"
        );
    }

    /// <summary>
    ///     With Moderation off, Fix repairs the bot's own overwrite in the mod log channel and nothing else, and lists
    ///     what it can't do under "Still to do by hand".
    /// </summary>
    [Fact]
    public async Task Fix_WithModerationOff_RepairsALogChannel_AndListsWhatIsLeftByHand()
    {
        await this.StartAsync(guild =>
            guild.SetOverwrite(guild.ModLog.Id, guild.Bot.Id, 1, 0, FakeGuild.EmbedLinksPermission)
        );
        await this._bot.SetModuleAsync(Module.Moderation, false);
        await this._bot.RunEffectAsync(
            Db<GrimoireRuntime>.Execute(
                GuildIssueSql.Record(
                    GuildIssueCatalog.CannotReadAuditLog(new GuildId(this.Guild.Id)),
                    DateTimeOffset.UtcNow.AddHours(-1)
                )
            )
        );
        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("fix")
        );

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(FixFile)
        );

        this._bot.Rest.Requests.Where(request =>
                request.Method == HttpMethod.Put
                && request.Path.Contains("/permissions/", StringComparison.Ordinal)
            )
            .Select(request => request.Path)
            .ShouldBe([$"channels/{this.Guild.ModLog.Id}/permissions/{this.Guild.Bot.Id}"]);
        this.Guild.OverwriteOf(this.Guild.ModLog.Id, this.Guild.Bot.Id)
            .ShouldBe((FakeGuild.EmbedLinksPermission, 0UL));
        reply.Description.ShouldStartWith(
            "**Fixed 1 of 2 problems.** I updated 1 channel:\n"
                + "- make sure I can post the moderation log in 1 channel"
        );
        reply.Description.ShouldContain(
            "**Still to do by hand:**\n- "
                + GuildIssueCatalog.CannotReadAuditLog(new GuildId(this.Guild.Id)).Summary
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private async Task StartAsync(
        Action<FakeGuild>? configure = null,
        ulong botPermissions = FullBot
    )
    {
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.BotPermissions = botPermissions;
            this._muteRoleId = guild.AddRole("Muted");
            configure?.Invoke(guild);
        });
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetMuteRoleAsync(this._muteRoleId);
    }

    /// <summary>Runs Fix as the admin and returns its report.</summary>
    private async Task<string> FixAsync()
    {
        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("fix")
        );
        await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(FixFile)
        );
        return this._bot.Rest.Requests.Last(interaction.IsOriginalResponseEdit).Files[FixFile];
    }

    private List<string> OverwritePuts(ulong channelId) =>
        [
            .. this
                ._bot.Rest.Requests.Where(request =>
                    request.Method == HttpMethod.Put
                    && request.Path.StartsWith(
                        $"channels/{channelId}/permissions/",
                        StringComparison.Ordinal
                    )
                )
                .Select(request => request.Path),
        ];
}
