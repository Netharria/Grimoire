// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

/// <summary>One guild's scan: what it asks Discord, what it removes, and when it changes nothing.</summary>
public sealed class SettingsScanTests
{
    private static readonly ChannelId _kept = new(400);
    private static readonly ChannelId _gone = new(500);
    private static readonly RoleId _goneRole = new(600);
    private static readonly RoleId _keptRole = new(601);
    private static readonly ModeratorId _bot = new(BotId.Value);

    private static TestEnv Env(ModuleStates? modules = null)
    {
        var env = new TestEnv();
        env.Settings.Has(
            Guild,
            modules
                ?? new ModuleStates
                {
                    MessageLog = true,
                    Leveling = true,
                    Moderation = true,
                }
        );
        env.Discord.HasBot(TheBot)
            .Has(new ChannelSnapshot(_kept, Some(Guild), "kept", DiscordChannelType.Text, None))
            .Has(new RoleSnapshot(_keptRole, Guild, "kept", 3, DiscordPermissions.None, false));
        env.Database.Affects(SettingsScanSql.RecordName, 1);
        return env;
    }

    private static Task<Fin<Unit>> Run(TestEnv env) =>
        env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.WorkerItem(nameof(SettingsScanService), "settings scan 10"),
                SettingsScan<GrimoireRuntime>.Run(Guild)
            )
        );

    private static object Outcome(TestEnv env) =>
        env
            .Telemetry.Spans.Last()
            .Tagged.Items.Find(tag => tag.Name == SettingsCleanupTelemetry.SettingsScanOutcome)
            .Map(tag => tag.Value)
            .IfNone("none");

    [Fact]
    public async Task A_deleted_log_channel_is_turned_off_by_the_bot_and_raises_the_scan_issue()
    {
        var env = Env();
        env.Settings.Has(
            Guild,
            new MessageLogConfig { DeleteLogChannel = _gone, EditLogChannel = _kept }
        );

        await Run(env).ShouldSucceed();

        var latest = env.Settings.Versions<MessageLogConfig>(Guild).Last();
        latest.Document.ShouldBe(new MessageLogConfig { EditLogChannel = _kept });
        latest.Provenance.ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(_bot);
        var issue = env.GuildIssues.Reported.ShouldHaveSingleItem();
        issue.Code.ShouldBe("settings.removed:scan");
        issue.Summary.ShouldBe(
            "Some channels and roles my settings named were deleted while I was offline or their "
                + "module was off, so I turned off the delete log."
        );
        env.Database.Calls.Map(call => call.Name).ShouldBe([SettingsScanSql.RecordName]);
    }

    [Fact]
    public async Task Several_deleted_targets_in_one_document_are_one_write()
    {
        var env = Env();
        env.Settings.Has(
            Guild,
            XpExclusions
                .Empty.Add([
                    new XpTarget.Channel(_gone),
                    new XpTarget.Role(_goneRole),
                    new XpTarget.Channel(_kept),
                ])
                .Document
        );

        await Run(env).ShouldSucceed();

        var versions = env.Settings.Versions<XpExclusions>(Guild);
        versions.Count.ShouldBe(2);
        versions
            .Last()
            .Document.ShouldBe(XpExclusions.Empty.Add([new XpTarget.Channel(_kept)]).Document);
        env.GuildIssues.Reported.ShouldBeEmpty();
        env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                "Some channels and roles my settings named were deleted while I was offline or their module was off, so I "
                    + "removed 2 XP exclusions."
            );
    }

    [Fact]
    public async Task Only_what_Discord_answers_deleted_is_removed()
    {
        var env = Env();
        var hidden = new ChannelId(501);
        var thread = new ChannelId(502);
        env.Settings.Has(
            Guild,
            new MessageLogConfig
            {
                DeleteLogChannel = hidden,
                EditLogChannel = thread,
                BulkDeleteLogChannel = _gone,
            }
        );
        env.Discord.Answers(new SettingTarget.Channel(hidden), new TargetExistence.Hidden())
            .Answers(new SettingTarget.Channel(thread), new TargetExistence.Present());

        await Run(env).ShouldSucceed();

        env.Settings.Versions<MessageLogConfig>(Guild)
            .Last()
            .Document.ShouldBe(
                new MessageLogConfig { DeleteLogChannel = hidden, EditLogChannel = thread }
            );
        env.Telemetry.Counts.Filter(count => count.Counter == Counter.SettingsScanExistence)
            .Count.ShouldBe(3);
    }

    [Fact]
    public async Task What_the_layout_holds_is_never_looked_up()
    {
        var env = Env();
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = _kept })
            .Has(Guild, new ModerationConfig { MuteRole = _keptRole });

        await Run(env).ShouldSucceed();

        env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.SettingsScanExistence
        );
        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.GuildIssues.Reported.ShouldBeEmpty();
        env.GuildLog.Sent.ShouldBeEmpty();
        env.Database.Calls.Map(call => call.Name).ShouldBe([SettingsScanSql.RecordName]);
    }

    [Fact]
    public async Task A_module_that_is_off_is_neither_read_nor_changed()
    {
        var env = Env(new ModuleStates { Leveling = true });
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = _gone });

        await Run(env).ShouldSucceed();

        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.SettingsScanExistence
        );
    }

    [Fact]
    public async Task A_deleted_mute_role_is_cleared_and_must_be_set_again()
    {
        var env = Env();
        env.Settings.Has(Guild, new ModerationConfig { MuteRole = _goneRole });

        await Run(env).ShouldSucceed();

        env.Settings.Versions<ModerationConfig>(Guild).Last().Document.MuteRole.ShouldBeNull();
        env.GuildIssues.Reported.ShouldHaveSingleItem()
            .Summary.ShouldEndWith("so I cleared the mute role.");
    }

    [Fact]
    public async Task A_guild_out_of_reach_stops_the_lookups_and_changes_nothing()
    {
        var env = Env();
        env.Settings.Has(
            Guild,
            new MessageLogConfig { DeleteLogChannel = new ChannelId(501), EditLogChannel = _gone }
        );
        env.Discord.Answers(
            new SettingTarget.Channel(new ChannelId(501)),
            new TargetExistence.GuildUnreachable()
        );

        await Run(env).ShouldSucceed();

        env.Telemetry.Counts.Filter(count => count.Counter == Counter.SettingsScanExistence)
            .Count.ShouldBe(1);
        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.Database.Calls.ShouldBeEmpty();
        Outcome(env).ShouldBe("guild_unreachable");
    }

    [Fact]
    public async Task A_guild_Discord_does_not_confirm_is_neither_changed_nor_recorded()
    {
        var env = Env();
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = _gone });
        env.Discord.NotJoined(Guild);

        await Run(env).ShouldSucceed();

        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.GuildIssues.Reported.ShouldBeEmpty();
        env.Database.Calls.ShouldBeEmpty();
        Outcome(env).ShouldBe("not_joined");
    }

    [Fact]
    public async Task A_guild_whose_layout_is_not_found_is_skipped()
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, new ModuleStates { MessageLog = true })
            .Has(Guild, new MessageLogConfig { DeleteLogChannel = _gone });

        await Run(env).ShouldSucceed();

        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.Database.Calls.ShouldBeEmpty();
        Outcome(env).ShouldBe("guild_gone");
    }

    [Fact]
    public async Task An_outage_reading_the_layout_fails_the_item_without_writing()
    {
        var env = Env();
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = _gone });
        env.Discord.Fails(
            "Discord.GetLayout",
            Unavailable.From("Discord is down.", new TimeoutException())
        );

        (await Run(env)).IsFail.ShouldBeTrue();

        env.Settings.Versions<MessageLogConfig>(Guild).Count.ShouldBe(1);
        env.Database.Calls.ShouldBeEmpty();
    }
}

/// <summary>What the scan looks up, and what it takes as deleted.</summary>
public sealed class ScanPlanTests
{
    private static readonly ChannelId _held = new(1);
    private static readonly ChannelId _missing = new(2);
    private static readonly RoleId _heldRole = new(3);
    private static readonly RoleId _missingRole = new(4);

    private static GuildLayout Layout() =>
        new(
            Guild,
            [new RoleSnapshot(_heldRole, Guild, "r", 1, DiscordPermissions.None, false)],
            [
                new ChannelLayout(
                    new ChannelSnapshot(_held, Some(Guild), "c", DiscordChannelType.Text, None),
                    []
                ),
            ],
            TheBot
        );

    private static ConfiguredSettings Settings(
        Option<ModerationConfig> moderation = default,
        Option<UserLogConfig> userLog = default,
        Option<(LevelingConfig, LevelRewards, XpExclusions)> leveling = default
    ) => new(GeneralConfig.Empty, moderation, None, None, userLog, leveling, None);

    [Fact]
    public void Each_missing_target_is_asked_once_channels_first_and_held_ones_never()
    {
        var plan = ScanPlan.Of(
            Layout(),
            Settings(
                new ModerationConfig { MuteRole = _missingRole },
                new UserLogConfig
                {
                    JoinLogChannel = _missing,
                    LeaveLogChannel = _missing,
                    AvatarLogChannel = _held,
                },
                (
                    LevelingConfig.Empty,
                    LevelRewards.Empty,
                    XpExclusions
                        .Empty.Add([new XpTarget.Role(_missingRole), new XpTarget.Role(_heldRole)])
                        .Document
                )
            )
        );

        plan.ShouldBe([new SettingTarget.Channel(_missing), new SettingTarget.Role(_missingRole)]);
    }

    [Fact]
    public void Nothing_configured_asks_nothing() =>
        ScanPlan.Of(Layout(), Settings()).ShouldBeEmpty();

    [Fact]
    public void Only_deleted_answers_are_removed() =>
        ScanPlan
            .Deleted([
                (new SettingTarget.Channel(_missing), new TargetExistence.Deleted()),
                (new SettingTarget.Channel(_held), new TargetExistence.Hidden()),
                (new SettingTarget.Channel(new ChannelId(9)), new TargetExistence.OtherGuild()),
                (new SettingTarget.Role(_missingRole), new TargetExistence.Deleted()),
                (new SettingTarget.Role(_heldRole), new TargetExistence.Present()),
            ])
            .ShouldBe(new DeletedTargets([_missing], [_missingRole]));
}

/// <summary>The worker's tick: the download gate, the due guilds and one item each.</summary>
public sealed class SettingsScanServiceTests
{
    private readonly TestEnv _env = new();

    private Task Tick() =>
        new SettingsScanService(this._env.Env).RunTickAsync(CancellationToken.None);

    [Fact]
    public async Task Before_the_guild_download_nothing_is_read()
    {
        this._env.Discord.Downloaded = false;

        await this.Tick();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_due_guilds_are_asked_for_with_a_week_and_the_limit()
    {
        this._env.Discord.Guilds = Seq(Guild);
        this._env.Database.Returns<SettingsScanSql.DueGuild>(SettingsScanSql.DueName);

        await this.Tick();

        var due = this._env.Database.Calls.ShouldHaveSingleItem();
        due.Name.ShouldBe(SettingsScanSql.DueName);
        Value(due.Parameters!, "Joined").ShouldBe(new[] { (long)Guild.Value });
        Value(due.Parameters!, "Before").ShouldBe(TestEnv.Start - TimeSpan.FromDays(7));
        Value(due.Parameters!, "Limit").ShouldBe(SettingsScanService.Limit);
    }

    [Fact]
    public async Task Each_due_guild_is_scanned_as_its_own_item()
    {
        var other = new GuildId(11);
        this._env.Discord.Guilds = Seq(Guild, other);
        this._env.Database.Returns(
            SettingsScanSql.DueName,
            new SettingsScanSql.DueGuild(new GuildId(10)),
            new SettingsScanSql.DueGuild(new GuildId(11))
        );

        await this.Tick();

        this._env.Telemetry.Spans.Filter(span => span.Operation.Kind == OperationKind.WorkerItem)
            .Count.ShouldBe(2);
    }

    private static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
