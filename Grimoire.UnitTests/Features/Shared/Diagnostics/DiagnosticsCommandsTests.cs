// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.ListEditor;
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

/// <summary>A guild in the fake runtime for the diagnostics' pipelines: @everyone, a mute role and the bot.</summary>
internal static class DiagnosticsGuild
{
    public static readonly RoleId MuteRole = new(400);
    public static readonly RoleId Helpers = new(401);
    public static readonly DiscordPermissions Speak = LockPermissions.TextSet;

    public static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("Diagnostics Check"), Call()).ShouldSucceed();

    public static TestEnv Env(
        bool moderation = true,
        int channels = 1,
        DiscordPermissions? bot = null
    )
    {
        var env = new TestEnv();
        env.Database.Returns<RecordedIssueRow>(GuildIssueSql.RecentName);
        env.Settings.Has(Guild, new ModuleStates { Moderation = moderation })
            .Has(Guild, new ModerationConfig { MuteRole = MuteRole });
        env.Discord.Has(
                new RoleSnapshot(
                    new RoleId(Guild.Value),
                    Guild,
                    "@everyone",
                    0,
                    new DiscordPermissions(DiscordPermission.ViewChannel) | Speak,
                    false
                )
            )
            .Has(new RoleSnapshot(MuteRole, Guild, "Muted", 5, DiscordPermissions.None, false))
            .Has(new RoleSnapshot(Helpers, Guild, "Helpers", 3, DiscordPermissions.None, false))
            .HasBot(
                TheBot with
                {
                    Permissions = bot ?? new DiscordPermissions(DiscordPermission.Administrator),
                }
            );
        foreach (var index in Enumerable.Range(0, channels))
            env.Discord.Has(
                new ChannelSnapshot(
                    new ChannelId(1000 + (ulong)index),
                    Guild,
                    $"c{index}",
                    DiscordChannelType.Text,
                    None
                )
            );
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

        env.Command.ProgressEdits.Map(embed => embed.Description)
            .ShouldBe([
                DiagnosticsEmbeds.Reading,
                "Step 2 of 3: checking 1 channel and 2 roles…",
                GuildDiagnostics.Planning,
            ]);
        reply.File.ShouldBeSome().Name.ShouldBe("server-diagnostics.md");
        reply.Embed.Description.ShouldStartWith("### Moderation\n");
        reply.Embed.Description.ShouldNotContain("Moderation is off");
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task With_moderation_off_it_reads_none_of_moderations_documents_and_says_it_skipped_them()
    {
        var env = DiagnosticsGuild.Env(false);

        var reply = await Check(env).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "### General\nNothing set up to check.\n\n"
                + "Moderation is off, so its checks were skipped.\n"
                + "Spam filter is off, so its checks were skipped.\n"
                + "Message log is off, so its checks were skipped.\n"
                + "User log is off, so its checks were skipped.\n"
                + "Leveling is off, so its checks were skipped."
        );
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        env.Journal.Entries.ShouldNotContain(entry =>
            entry.Contains("settings.read Moderation", StringComparison.Ordinal)
            || entry.Contains("DiagnosticsIgnores", StringComparison.Ordinal)
        );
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
                DiagnosticsEmbeds.Reading,
                "Step 2 of 3: checking 250 channels and 2 roles…",
                "Checked 100 of 250 channels…",
                "Checked 200 of 250 channels…",
                GuildDiagnostics.Planning,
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
            .Map(count => toSeq(count.Tags.Items.Map(tag => $"{tag.Name}={tag.Value}")))
            .ShouldBe([
                [
                    "grimoire.diagnostics.module=moderation",
                    "grimoire.diagnostics.kind=mute_role_not_denied",
                ],
                [
                    "grimoire.diagnostics.module=moderation",
                    "grimoire.diagnostics.kind=mute_role_not_denied",
                ],
            ]);
    }
}

public sealed class IgnoreListCommandsTests
{
    private static readonly DiagnosticsTarget _role = new DiagnosticsTarget.Role(
        DiagnosticsGuild.Helpers
    );
    private static readonly DiagnosticsTarget _someone = new DiagnosticsTarget.Member(
        new UserId(77)
    );

    private readonly TestEnv _env = DiagnosticsGuild.Env();

    [Fact]
    public void The_list_editor_adds_and_removes_returning_only_what_changed()
    {
        var set = DiagnosticsIgnoreEditor.List;
        var start = DiagnosticsIgnoreList.Empty.Add([_someone]).Document;
        Seq<ListTarget> picked =
        [
            new ListTarget.Role(DiagnosticsGuild.Helpers),
            new ListTarget.Member(new UserId(77)),
        ];

        var (added, newlyAdded) = set.Add(start, picked);
        var (removed, gone) = set.Remove(added, [new ListTarget.Role(DiagnosticsGuild.Helpers)]);

        newlyAdded.ShouldBe([new ListTarget.Role(DiagnosticsGuild.Helpers)]);
        set.Items(added).ShouldBe(picked);
        gone.ShouldBe([new ListTarget.Role(DiagnosticsGuild.Helpers)]);
        removed.ShouldBe(start);
        (set.Module, set.Permission).ShouldBe((Module.Moderation, DiscordPermission.ManageGuild));
    }

    [Fact]
    public async Task View_leaves_out_deleted_roles_and_keeps_members()
    {
        this._env.Settings.Has(
            Guild,
            DiagnosticsIgnoreList
                .Empty.Add([_role, new DiagnosticsTarget.Role(new RoleId(999)), _someone])
                .Document
        );

        var embed = (
            await this
                ._env.Run(ViewDiagnosticsIgnores<CommandRuntime>.Run(DiagnosticsGuild.TheCall))
                .ShouldSucceed()
        ).Embed;

        embed
            .Fields!.Select(field => (field.Name, field.Value))
            .ShouldBe([("Roles", "<@&401>"), ("Members", "<@77>")]);
    }

    [Fact]
    public async Task View_lists_members_by_id()
    {
        this._env.Settings.Has(
            Guild,
            DiagnosticsIgnoreList
                .Empty.Add([
                    new DiagnosticsTarget.Member(new UserId(90)),
                    new DiagnosticsTarget.Member(new UserId(30)),
                ])
                .Document
        );

        (
            await this
                ._env.Run(ViewDiagnosticsIgnores<CommandRuntime>.Run(DiagnosticsGuild.TheCall))
                .ShouldSucceed()
        )
            .Embed.Fields![^1]
            .Value.ShouldBe("<@30> <@90>");
    }
}
