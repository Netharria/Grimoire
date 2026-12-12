// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     The diagnostics report that follows <c>/Mutes Refresh</c>.
/// </summary>
[Collection("Test collection")]
public sealed class ModerationLeftoverTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string ReportFile = "server-diagnostics.txt";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     A role that allows Send Messages in a channel would let muted members talk there, and the report
    ///     that follows /Mutes Refresh flags that channel.
    /// </summary>
    [Fact]
    public async Task MutesRefresh_FollowUp_FlagsAChannelWhereARoleCanStillSpeak()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        (await this.Settings.SetMuteRole(new GuildId(this.Guild.Id), new ModeratorId(this.Guild.Owner.Id), new RoleId(roleId),
            TestContext.Current.CancellationToken)).ShouldBeSaved();
        this.Guild.SetOverwrite(this.Guild.General.Id, this.Guild.HigherRoleId, 0,
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission, 0);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("refresh"));
        var followUp = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                           && request.Path.EndsWith($"/{interaction.Token}", StringComparison.Ordinal),
            TimeSpan.FromSeconds(15));

        followUp.Json!["embeds"]![0]!["title"]!.GetValue<string>().ShouldBe("Server diagnostics");
        var report = followUp.Files[ReportFile];
        report.ShouldContain($"Roles can still post while muted (1 channel)\n  Fix (by hand): remove the allow for those roles in the channel, or ignore the roles if that's intended.\n    #{this.Guild.General.Name}: Higher\n");
    }
}
