// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

/// <summary>
///     A guild with Moderation off whose moderation log is <see cref="Logs" />, where the bot's own overwrite denies
///     Embed Links; the bot holds what a log needs in the server, and Manage Roles.
/// </summary>
internal static class LogGuild
{
    public static readonly ChannelId Logs = new(1000);
    public static readonly ChannelId Deleted = new(4040);

    public static readonly DiscordPermissions BotHolds = new(DiscordPermission.ViewChannel,
        DiscordPermission.SendMessages, DiscordPermission.EmbedLinks, DiscordPermission.AttachFiles,
        DiscordPermission.ManageRoles, DiscordPermission.ManageMessages);

    public static TestEnv Env(ChannelId? log = null, bool denied = true)
    {
        var env = DiagnosticsGuild.Env(moderation: false, bot: BotHolds);
        env.Settings.Has(Guild, new GeneralConfig { ModerationLogChannel = log ?? Logs });
        if (denied)
            env.Discord.HasOverwrite(Logs, new OverwriteSnapshot(new OverwriteTarget.Member(BotId),
                new Overwrite(DiscordPermissions.None, new DiscordPermissions(DiscordPermission.EmbedLinks))));
        return env;
    }

    public static RecordedIssueRow Row(IssueCheck check, string code) =>
        new((long)Guild.Value, code, $"Summary of {code}.", "Give my role **Manage Messages**.",
            IssueCheckJson.Serialize(check), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), 2);
}

public sealed class SettingsCheckPipelineTests
{
    private static Task<Fin<Reply>> Check(TestEnv env) =>
        env.Run(CheckDiagnostics<CommandRuntime>.Run(DiagnosticsGuild.TheCall));

    [Fact]
    public async Task A_log_fix_would_repair_is_automatic_and_counted_in_what_fix_can_do()
    {
        var reply = await Check(LogGuild.Env()).ShouldSucceed();

        reply.Embed.Description.ShouldStartWith("### General\n- I can't post the moderation log in <#1000>: I need "
                                                + "**Embed Links** there. *Automatic:* run `/Diagnostics Fix`.");
        reply.Embed.Description!.ShouldContain("**`/Diagnostics Fix` can fix 1 of 1 problem.** It would update 1 channel:\n"
                                              + "- make sure I can post the moderation log in 1 channel");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
    }

    [Fact]
    public async Task A_log_set_to_a_deleted_channel_is_looked_up_once_and_reported()
    {
        var env = LogGuild.Env(LogGuild.Deleted, denied: false);

        var reply = await Check(env).ShouldSucceed();

        reply.Embed.Description!.ShouldContain("The moderation log's channel no longer exists. *By hand:* choose another "
                                              + "channel with `/GeneralSettings ModLogChannel`, or turn the setting off.");
        env.Journal.Entries.Count(entry => entry.Contains("Discord.GetChannel", StringComparison.Ordinal)).ShouldBe(1);
        env.Telemetry.Spans.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_lookup_during_an_outage_fails_the_command()
    {
        var env = LogGuild.Env(LogGuild.Deleted, denied: false);
        env.Discord.Fails("Discord.GetChannel", FakeDiscord.Outage());

        (await Check(env).ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task A_failed_read_of_the_recent_issues_fails_the_command()
    {
        var env = LogGuild.Env();
        env.Database.Fails(GuildIssueSql.RecentName, FakeDiscord.Outage());

        (await Check(env).ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task Recent_issues_that_still_hold_are_shown_and_fixed_ones_cleared_with_the_time_read()
    {
        var env = LogGuild.Env(denied: false);
        env.Database.Returns(GuildIssueSql.RecentName,
                LogGuild.Row(new IssueCheck.PermissionsIn(LogGuild.Logs, [DiscordPermission.ManageMessages]), "fixed"),
                LogGuild.Row(new IssueCheck.None(), "unknown"))
            .Affects(GuildIssueSql.ResolveName, 1);

        var reply = await Check(env).ShouldSucceed();

        reply.Embed.Description!.ShouldContain("### Recent problems\nProblems I ran into in the past week that are still "
                                              + "there, newest first. I cleared 1 that is fixed now.\n"
                                              + "- Summary of unknown. *By hand:* give my role **Manage Messages**. — "
                                              + "last seen <t:86400:R>, 2 times.");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        env.Database.Calls.Filter(sql => sql.Name == GuildIssueSql.ResolveName).ShouldHaveSingleItem();
        env.Telemetry.Counts.Filter(count => count.Counter is Counter.GuildIssuesRechecked).Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_issue_fix_would_repair_is_labelled_automatic()
    {
        var env = LogGuild.Env(denied: false);
        env.Discord.HasOverwrite(LogGuild.Logs, new OverwriteSnapshot(new OverwriteTarget.Member(BotId),
            new Overwrite(DiscordPermissions.None, new DiscordPermissions(DiscordPermission.ManageMessages))));
        env.Database.Returns(GuildIssueSql.RecentName,
            LogGuild.Row(new IssueCheck.PermissionsIn(LogGuild.Logs, [DiscordPermission.ManageMessages]), "spam"));

        var reply = await Check(env).ShouldSucceed();

        reply.Embed.Description!.ShouldContain("- Summary of spam. *Automatic:* run `/Diagnostics Fix`.");
        reply.Embed.Description!.ShouldContain("- give myself what Discord refused me in 1 channel");
    }

    [Fact]
    public async Task A_failed_delete_of_the_cleared_issues_does_not_fail_the_command()
    {
        var env = LogGuild.Env(denied: false);
        env.Database.Returns(GuildIssueSql.RecentName,
                LogGuild.Row(new IssueCheck.PermissionsIn(LogGuild.Logs, [DiscordPermission.ManageMessages]), "fixed"))
            .Fails(GuildIssueSql.ResolveName, FakeDiscord.Outage());

        (await Check(env).ShouldSucceed()).Embed.Description!.ShouldContain("Cleared 1 problem that is fixed now.");
    }
}

public sealed class SettingsFixPipelineTests
{
    private static Task<Fin<Reply>> Fix(TestEnv env) => env.Run(FixDiagnostics<CommandRuntime>.Run(FixGuild.TheCall));

    [Fact]
    public async Task With_moderation_off_it_repairs_a_log_channel_and_writes_nothing_else()
    {
        var env = LogGuild.Env();

        var reply = await Fix(env).ShouldSucceed();

        var change = env.Discord.OverwriteChanges.ShouldHaveSingleItem();
        change.Channel.ShouldBe(LogGuild.Logs);
        change.Target.ShouldBe(FixGuild.Bot);
        change.Overwrite.ShouldBe(new Overwrite(new DiscordPermissions(DiscordPermission.EmbedLinks),
            DiscordPermissions.None));
        change.Reason.ShouldEndWith(": so I can post the logs here.");
        reply.Embed.Description.ShouldBe("**Fixed 1 of 1 problem.** I updated 1 channel:\n"
                                         + "- make sure I can post the moderation log in 1 channel");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
    }

    [Fact]
    public async Task With_moderation_off_and_nothing_to_repair_it_writes_nothing_and_lists_what_is_left()
    {
        var env = LogGuild.Env(LogGuild.Deleted, denied: false);

        var reply = await Fix(env).ShouldSucceed();

        env.Discord.OverwriteChanges.ShouldBeEmpty();
        reply.Embed.Description.ShouldStartWith(FixEmbeds.NothingICanChange);
        reply.Embed.Description!.ShouldContain("**Still to do by hand:**\n- The moderation log's channel no longer exists.");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        reply.File.ShouldBeSome().Text.ShouldContain("### General\n\n- The moderation log's channel no longer exists.");
    }

    [Fact]
    public async Task An_issue_fix_repaired_is_cleared_from_the_layout_it_left()
    {
        var env = LogGuild.Env(denied: false);
        env.Discord.HasOverwrite(LogGuild.Logs, new OverwriteSnapshot(new OverwriteTarget.Member(BotId),
            new Overwrite(DiscordPermissions.None, new DiscordPermissions(DiscordPermission.ManageMessages))));
        env.Database.Returns(GuildIssueSql.RecentName,
                LogGuild.Row(new IssueCheck.PermissionsIn(LogGuild.Logs, [DiscordPermission.ManageMessages]), "spam"))
            .Affects(GuildIssueSql.ResolveName, 1);

        var reply = await Fix(env).ShouldSucceed();

        env.Discord.OverwriteChanges.ShouldHaveSingleItem().Reason.ShouldEndWith(": so I can do what Discord refused here.");
        env.Database.Calls.Filter(sql => sql.Name == GuildIssueSql.ResolveName).ShouldHaveSingleItem();
        reply.Embed.Description!.ShouldContain("- give myself what Discord refused me in 1 channel");
        reply.Embed.Description!.ShouldNotContain("Still to do");
    }

    [Fact]
    public async Task With_moderation_on_the_repair_is_merged_into_the_bots_overwrite_in_one_write()
    {
        var env = LogGuild.Env();
        env.Settings.Has(Guild, new ModuleStates { Moderation = true });

        await Fix(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Filter(change => change.Channel == LogGuild.Logs && change.Target == FixGuild.Bot)
            .ShouldHaveSingleItem().Overwrite.Allowed.HasPermission(DiscordPermission.EmbedLinks).ShouldBeTrue();
    }
}
