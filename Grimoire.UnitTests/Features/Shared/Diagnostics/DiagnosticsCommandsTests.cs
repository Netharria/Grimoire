// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

/// <summary>A guild in the fake runtime for the diagnostics' pipelines: @everyone, a mute role and the bot.</summary>
internal static class DiagnosticsGuild
{
    public static readonly RoleId MuteRole = new(400);
    public static readonly RoleId Helpers = new(401);
    public static readonly DiscordPermissions Speak = PermissionValues.LockPermissions;

    public static ModeratorCall TheCall => ModeratorCall.Of(Slash("Diagnostics Check"), Call()).ShouldSucceed();

    public static TestEnv Env(bool moderation = true, int channels = 1, DiscordPermissions? bot = null)
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, new ModuleStates { Moderation = moderation })
            .Has(Guild, new ModerationConfig { MuteRole = MuteRole });
        env.Discord.Has(new RoleSnapshot(new RoleId(Guild.Value), Guild, "@everyone", 0,
                new DiscordPermissions(DiscordPermission.ViewChannel) | Speak, false))
            .Has(new RoleSnapshot(MuteRole, Guild, "Muted", 5, DiscordPermissions.None, false))
            .Has(new RoleSnapshot(Helpers, Guild, "Helpers", 3, DiscordPermissions.None, false))
            .HasBot(TheBot with { Permissions = bot ?? new DiscordPermissions(DiscordPermission.Administrator) });
        foreach (var index in Enumerable.Range(0, channels))
            env.Discord.Has(new ChannelSnapshot(new ChannelId(1000 + (ulong)index), Guild, $"c{index}",
                DiscordChannelType.Text, None));
        return env;
    }
}

public sealed class CheckDiagnosticsTests
{
    private static Task<Fin<Reply>> Check(TestEnv env) =>
        env.Run(CheckDiagnostics<CommandRuntime>.Run(DiagnosticsGuild.TheCall));

    [Fact]
    public async Task It_shows_the_three_milestones_then_replies_with_the_file_and_no_log()
    {
        var env = DiagnosticsGuild.Env();

        var reply = await Check(env).ShouldSucceed();

        env.Command.ProgressEdits.Map(embed => embed.Description).ShouldBe([
            DiagnosticsEmbeds.Reading, "Step 2 of 3: checking 1 channel and 2 roles…", DiagnosticsEmbeds.Planning
        ]);
        reply.File.ShouldBeSome().Name.ShouldBe("server-diagnostics.txt");
        reply.Embed.Description.ShouldStartWith("### Moderation\n");
        reply.Embed.Description.ShouldNotContain("is off");
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task With_moderation_off_it_reads_none_of_moderations_documents_and_says_it_skipped_them()
    {
        var env = DiagnosticsGuild.Env(moderation: false);

        var reply = await Check(env).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Moderation is off, so its checks were skipped.");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        env.Journal.Entries.ShouldNotContain(entry => entry.Contains("settings.read Moderation", StringComparison.Ordinal)
                                                      || entry.Contains("DiagnosticsIgnores", StringComparison.Ordinal));
        env.Telemetry.Counts.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_layout_fails_the_command()
    {
        var env = DiagnosticsGuild.Env();
        env.Discord.Fails("Discord.GetLayout", FakeDiscord.Outage());

        (await Check(env).ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task A_failed_settings_read_fails_the_command()
    {
        var env = DiagnosticsGuild.Env();
        env.Settings.Fails<DiagnosticsIgnoreList>(FakeDiscord.Outage());

        (await Check(env).ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task A_large_server_gets_a_counted_update_per_batch_when_a_second_has_passed()
    {
        var env = DiagnosticsGuild.Env(channels: 250);
        env.Clock.Elapsed = TimeSpan.FromSeconds(2);

        await Check(env).ShouldSucceed();

        env.Command.ProgressEdits.Map(embed => embed.Description)
            .ShouldBe([
                DiagnosticsEmbeds.Reading, "Step 2 of 3: checking 250 channels and 2 roles…",
                "Checked 100 of 250 channels…", "Checked 200 of 250 channels…", DiagnosticsEmbeds.Planning
            ]);
    }

    [Fact]
    public async Task A_server_of_exactly_one_batch_gets_no_counted_update()
    {
        var env = DiagnosticsGuild.Env(channels: 100);
        env.Clock.Elapsed = TimeSpan.FromSeconds(2);

        await Check(env).ShouldSucceed();

        env.Command.ProgressEdits.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Counted_updates_within_a_second_of_the_last_are_skipped()
    {
        var env = DiagnosticsGuild.Env(channels: 250);

        await Check(env).ShouldSucceed();

        env.Command.ProgressEdits.Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_failed_progress_edit_does_not_fail_the_check()
    {
        var env = DiagnosticsGuild.Env();
        env.Command.ProgressFails = FakeDiscord.Outage();

        await Check(env).ShouldSucceed();
    }

    [Fact]
    public async Task Each_problem_is_counted_by_kind_and_the_totals_tagged()
    {
        var env = DiagnosticsGuild.Env(channels: 2);

        await Check(env).ShouldSucceed();

        env.Telemetry.Counts.Filter(count => count.Counter is Counter.DiagnosticsFindings)
            .Map(count => count.Tags.Items.Single().Value).ShouldBe(["mute_role_not_denied", "mute_role_not_denied"]);
    }
}

public sealed class IgnoreRequestTests
{
    private static IgnoreInput Input(params DiagnosticsTarget[] targets) => new(Call(), toSeq(targets), 0);

    [Fact]
    public void No_targets_is_invalid_with_each_commands_wording()
    {
        IgnoreRequest.Validate(Slash("Diagnostics Ignore Add"), Input(), DiagnosticsEmbeds.NothingToIgnore)
            .ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe(DiagnosticsEmbeds.NothingToIgnore);
        IgnoreRequest.Validate(Slash("Diagnostics Ignore Remove"), Input(), DiagnosticsEmbeds.NothingToStopIgnoring)
            .ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe(DiagnosticsEmbeds.NothingToStopIgnoring);
    }

    [Fact]
    public void Outside_a_guild_and_without_targets_both_errors_are_collected()
        => IgnoreRequest.Validate(Slash("Diagnostics Ignore Add") with { Guild = None }, Input(),
                DiagnosticsEmbeds.NothingToIgnore)
            .ShouldFail().AsIterable().Count().ShouldBe(2);
}

public sealed class IgnoreListCommandsTests
{
    private static readonly DiagnosticsTarget Role = new DiagnosticsTarget.Role(DiagnosticsGuild.Helpers);
    private static readonly DiagnosticsTarget Someone = new DiagnosticsTarget.Member(new UserId(77));

    private readonly TestEnv _env = DiagnosticsGuild.Env();

    private static IgnoreRequest Request(int skipped, params DiagnosticsTarget[] targets) =>
        IgnoreRequest.Validate(Slash("Diagnostics Ignore Add"), new IgnoreInput(Call(), toSeq(targets), skipped),
            DiagnosticsEmbeds.NothingToIgnore).ShouldSucceed();

    [Fact]
    public async Task Add_names_only_what_it_added_logs_it_and_stores_it_by_the_moderator()
    {
        this._env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty.Add([Someone]).Document);

        var reply = await this._env.Run(IgnoreForDiagnostics<CommandRuntime>.Run(Request(1, Role, Someone)))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe("<@&401> is now ignored by the diagnostics.\n"
                                         + "Skipped 1 item(s) that are not roles or members.");
        reply.Log.ShouldBeSome().Message.Embeds.Single().Description
            .ShouldBe($"<@{Moderator.Value}>: <@&401> is now ignored by the diagnostics.\n"
                      + "Skipped 1 item(s) that are not roles or members.");
        this._env.Settings.Versions<DiagnosticsIgnoreList>(Guild).Last().Provenance
            .ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(new ModeratorId(Moderator.Value));
    }

    [Fact]
    public async Task Add_of_what_is_already_ignored_is_a_yellow_reply_without_a_log()
    {
        this._env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty.Add([Role]).Document);

        var reply = await this._env.Run(IgnoreForDiagnostics<CommandRuntime>.Run(Request(0, Role))).ShouldSucceed();

        reply.Embed.Description.ShouldBe(DiagnosticsEmbeds.AlreadyIgnored);
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Remove_takes_off_what_was_ignored_and_says_when_nothing_was()
    {
        this._env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty.Add([Role]).Document);

        (await this._env.Run(StopIgnoringForDiagnostics<CommandRuntime>.Run(Request(0, Role, Someone))).ShouldSucceed())
            .Embed.Description.ShouldBe("<@&401> is no longer ignored by the diagnostics.");
        (await this._env.Run(StopIgnoringForDiagnostics<CommandRuntime>.Run(Request(0, Role))).ShouldSucceed())
            .Embed.Description.ShouldBe(DiagnosticsEmbeds.NotIgnored);
    }

    [Fact]
    public async Task An_outage_fails_the_command()
    {
        this._env.Settings.Fails<DiagnosticsIgnoreList>(FakeDiscord.Outage());

        (await this._env.Run(IgnoreForDiagnostics<CommandRuntime>.Run(Request(0, Role))).ShouldFail())
            .ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task View_leaves_out_deleted_roles_and_keeps_members()
    {
        this._env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty
            .Add([Role, new DiagnosticsTarget.Role(new RoleId(999)), Someone]).Document);

        var embed = (await this._env.Run(ViewDiagnosticsIgnores<CommandRuntime>.Run(DiagnosticsGuild.TheCall))
            .ShouldSucceed()).Embed;

        embed.Fields!.Select(field => (field.Name, field.Value)).ShouldBe([("Roles", "<@&401>"), ("Members", "<@77>")]);
    }

    [Fact]
    public async Task View_lists_members_by_id()
    {
        this._env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty
            .Add([new DiagnosticsTarget.Member(new UserId(90)), new DiagnosticsTarget.Member(new UserId(30))]).Document);

        (await this._env.Run(ViewDiagnosticsIgnores<CommandRuntime>.Run(DiagnosticsGuild.TheCall)).ShouldSucceed())
            .Embed.Fields!.Last().Value.ShouldBe("<@30> <@90>");
    }
}

public sealed class IgnoredRoleDeletedTests
{
    private static readonly DeletedRole Deleted = new(Guild, DiagnosticsGuild.Helpers, "Helpers", new ModeratorId(BotId.Value));

    [Fact]
    public async Task An_ignored_role_comes_off_written_by_the_bot_and_the_mod_log_is_told()
    {
        var env = DiagnosticsGuild.Env();
        env.Settings.Has(Guild, DiagnosticsIgnoreList.Empty.Add([new DiagnosticsTarget.Role(DiagnosticsGuild.Helpers)]).Document);

        await env.Run(IgnoredRoleDeleted<GrimoireRuntime>.Run(Deleted)).ShouldSucceed();

        var latest = env.Settings.Versions<DiagnosticsIgnoreList>(Guild).Last();
        latest.Document.Roles.IsEmpty.ShouldBeTrue();
        latest.Provenance.ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(new ModeratorId(BotId.Value));
        env.GuildLog.Sent.ShouldHaveSingleItem().Message.Embeds.Single().Description
            .ShouldBe("The role **Helpers** (`401`) was deleted, so it is no longer ignored by the diagnostics.");
    }

    [Fact]
    public async Task A_role_that_was_not_ignored_posts_nothing()
    {
        var env = DiagnosticsGuild.Env();

        await env.Run(IgnoredRoleDeleted<GrimoireRuntime>.Run(Deleted)).ShouldSucceed();

        env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_moderation_off_it_reads_and_writes_nothing()
    {
        var env = DiagnosticsGuild.Env(moderation: false);

        await env.Run(IgnoredRoleDeleted<GrimoireRuntime>.Run(Deleted)).ShouldSucceed();

        env.Journal.Entries.ShouldNotContain(entry => entry.Contains("DiagnosticsIgnores", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_outage_fails_the_handler()
    {
        var env = DiagnosticsGuild.Env();
        env.Settings.Fails<DiagnosticsIgnoreList>(FakeDiscord.Outage());

        (await env.Run(IgnoredRoleDeleted<GrimoireRuntime>.Run(Deleted)).ShouldFail()).ShouldBeOfType<Unavailable>();
    }
}
