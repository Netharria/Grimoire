// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

/// <summary>A server for Fix: text channels 1000 on, and optionally a category with channels synced with it.</summary>
internal static class FixGuild
{
    public static readonly ChannelId Category = new(900);
    public static readonly ChannelId FirstSynced = new(901);
    public static readonly ChannelId SecondSynced = new(902);
    public static readonly OverwriteTarget Mute = new OverwriteTarget.Role(
        DiagnosticsGuild.MuteRole
    );
    public static readonly OverwriteTarget Bot = new OverwriteTarget.Member(BotId);

    public static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("Diagnostics Fix"), Call()).ShouldSucceed();

    public static TestEnv Env(
        int channels = 1,
        bool category = false,
        DiscordPermissions? bot = null
    )
    {
        var env = DiagnosticsGuild.Env(channels: channels, bot: bot);
        if (category)
            env.Discord.Has(
                    new ChannelSnapshot(Category, Guild, "staff", DiscordChannelType.Category, None)
                )
                .Has(
                    new ChannelSnapshot(
                        FirstSynced,
                        Guild,
                        "helpdesk",
                        DiscordChannelType.Text,
                        Some(Category)
                    )
                )
                .Has(
                    new ChannelSnapshot(
                        SecondSynced,
                        Guild,
                        "lounge",
                        DiscordChannelType.Text,
                        Some(Category)
                    )
                );
        return env;
    }

    public static Task<Fin<FixOutcome>> Apply(TestEnv env) =>
        env.Run(
            Discord<CommandRuntime>
                .GetLayout(Guild)
                .Bind(layout =>
                    ApplyFix<CommandRuntime>.Run(
                        TheCall,
                        layout,
                        [
                            ModerationDiagnostics.Rules(
                                Some(DiagnosticsGuild.MuteRole),
                                DiagnosticsIgnoreList.Empty
                            ),
                        ],
                        _ => [],
                        FixEmbeds.Fix
                    )
                )
        );
}

public sealed class ApplyFixTests
{
    [Fact]
    public async Task It_writes_each_channels_bot_overwrite_then_its_mute_deny_with_the_reason()
    {
        var env = FixGuild.Env(2);

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Map(change => (change.Channel.Value, change.Target))
            .ShouldBe([
                (1000UL, FixGuild.Bot),
                (1000UL, FixGuild.Mute),
                (1001UL, FixGuild.Bot),
                (1001UL, FixGuild.Mute),
            ]);
        env.Discord.OverwriteChanges.Filter(change => change.Target == FixGuild.Mute)
            .ForAll(change =>
                change.Overwrite == new Overwrite(DiscordPermissions.None, DiagnosticsGuild.Speak)
            )
            .ShouldBeTrue();
        env.Discord.OverwriteChanges.Map(change => change.Reason)
            .Distinct()
            .ShouldBe([
                $"/Diagnostics Fix, run by {TheModerator.User.Username.Value}: so mutes and locks work here.",
            ]);
        outcome.ChannelsChanged.ShouldBe(2);
        outcome.Still.Edits.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_synced_group_is_written_category_first_with_the_same_values()
    {
        var env = FixGuild.Env(0, true);

        await FixGuild.Apply(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Map(change => change.Channel)
            .Distinct()
            .ShouldBe([FixGuild.Category, FixGuild.FirstSynced, FixGuild.SecondSynced]);
        env.Discord.OverwriteChanges.Filter(change => change.Target == FixGuild.Mute)
            .Map(change => change.Overwrite)
            .Distinct()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_refused_category_stops_its_group_so_the_rest_stay_synced()
    {
        var env = FixGuild.Env(1, true);
        env.Discord.FailsIn(
            FixGuild.Category,
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Map(change => change.Channel)
            .Distinct()
            .ShouldBe([new ChannelId(1000)]);
        outcome.Failures.Map(failure => failure.Step.Channel.Id).ShouldBe([FixGuild.Category]);
        outcome
            .Untried.Map(notTried => notTried.Because)
            .Distinct()
            .ShouldBe([NotTriedBecause.CategoryFailed]);
        outcome.Unsynced.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_synced_channel_does_not_stop_its_group_and_is_no_longer_synced()
    {
        var env = FixGuild.Env(0, true);
        env.Discord.FailsIn(
            FixGuild.FirstSynced,
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Map(change => change.Channel)
            .Distinct()
            .ShouldBe([FixGuild.Category, FixGuild.SecondSynced]);
        outcome.Unsynced.Map(channel => channel.Id).ShouldBe([FixGuild.FirstSynced]);
        outcome
            .Results.OfType<StepResult.NotTried>()
            .ShouldHaveSingleItem()
            .Because.ShouldBe(NotTriedBecause.ChannelFailed);
    }

    [Fact]
    public async Task A_gone_channel_is_listed_as_gone_not_failed()
    {
        var env = FixGuild.Env(2);
        env.Discord.FailsIn(new ChannelId(1000), new NotFound("That channel no longer exists."));

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        outcome.Gone.Map(channel => channel.Id).ShouldBe([new ChannelId(1000)]);
        outcome.Failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_outage_stops_the_run_and_the_rest_is_not_tried()
    {
        var env = FixGuild.Env(3);
        env.Discord.FailsIn(new ChannelId(1001), FakeDiscord.Outage());

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        outcome.StoppedByOutage.ShouldBeTrue();
        outcome.ChannelsChanged.ShouldBe(1);
        toSeq(outcome.Results.OfType<StepResult.NotTried>())
            .Map(notTried => notTried.Step.Channel.Id)
            .Distinct()
            .ShouldBe([new ChannelId(1001), new ChannelId(1002)]);
        outcome.Still.Channels.ShouldBe(2);
    }

    [Fact]
    public async Task Any_other_error_fails_the_command()
    {
        var env = FixGuild.Env(2);
        env.Discord.FailsIn(new ChannelId(1000), Error.New("boom"));

        await FixGuild.Apply(env).ShouldFail();
    }

    [Fact]
    public async Task It_checks_again_from_what_it_wrote_without_reading_the_layout_again()
    {
        var env = FixGuild.Env(2);

        var outcome = await FixGuild.Apply(env).ShouldSucceed();

        env.Journal.Entries.Count(entry => entry == "discord Discord.GetLayout").ShouldBe(1);
        outcome.FoundProblems.ShouldBe(2);
        outcome.LeftProblems.ShouldBe(0);
        outcome.Fixed.ShouldBe(2);
    }

    [Fact]
    public async Task It_logs_what_it_changed_before_returning_and_nothing_when_it_changed_nothing()
    {
        var env = FixGuild.Env();

        await FixGuild.Apply(env).ShouldSucceed();
        await FixGuild.Apply(env).ShouldSucceed();

        env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                $"<@{Moderator.Value}> ran `/Diagnostics Fix`: updated 1 channel so mutes and locks keep working."
            );
    }

    [Fact]
    public async Task It_shows_steps_two_and_three_with_counted_updates_once_a_second()
    {
        var env = FixGuild.Env(2);
        env.Clock.Elapsed = TimeSpan.FromSeconds(2);

        await FixGuild.Apply(env).ShouldSucceed();

        env.Command.ProgressEdits.Map(embed => embed.Description)
            .ShouldBe([
                "Step 2 of 3: updating 2 channels…",
                "Updated 1 of 2 channels…",
                "Updated 2 of 2 channels…",
                ApplyFix.CheckingAgain,
            ]);
    }

    [Fact]
    public async Task Counted_updates_within_a_second_are_skipped_and_nothing_to_change_shows_no_steps()
    {
        var env = FixGuild.Env(2);

        await FixGuild.Apply(env).ShouldSucceed();
        env.Command.ProgressEdits.Map(embed => embed.Description)
            .ShouldBe(["Step 2 of 3: updating 2 channels…", ApplyFix.CheckingAgain]);

        var again = await FixGuild.Apply(env).ShouldSucceed();
        again.Results.ShouldBeEmpty();
        env.Command.ProgressEdits.Count.ShouldBe(2);
    }

    [Fact]
    public async Task It_tags_the_root_span_and_counts_each_write()
    {
        var env = FixGuild.Env();
        env.Discord.FailsIn(
            new ChannelId(1000),
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await FixGuild.Apply(env).ShouldSucceed();

        env.Telemetry.Counts.Filter(count => count.Counter is Counter.DiagnosticsFixWrites)
            .Map(count =>
                $"{count.Tags.Find(FixTelemetry.DiagnosticsFixKind).IfNone("")}/"
                + $"{count.Tags.Find(FixTelemetry.DiagnosticsFixOutcome).IfNone("")}"
            )
            .ShouldBe(["bot_overwrite/forbidden", "mute_role_deny/not_tried"]);
    }

    [Fact]
    public void The_tags_count_the_writes_and_the_problems()
    {
        var tags = FixTelemetry.Tags(FixEmbedsTests.Outcome(2, 1));

        tags.Find(FixTelemetry.DiagnosticsFixDone).ShouldBe(Some<object>(4));
        tags.Find(FixTelemetry.DiagnosticsFixFailed).ShouldBe(Some<object>(1));
        tags.Find(FixTelemetry.DiagnosticsFixStopped).ShouldBe(Some<object>(false));
    }
}

public sealed class FixDiagnosticsTests
{
    private static Task<Fin<Reply>> Fix(TestEnv env) =>
        env.Run(FixDiagnostics<CommandRuntime>.Run(FixGuild.TheCall));

    [Fact]
    public async Task It_reads_then_fixes_and_replies_with_the_report()
    {
        var env = FixGuild.Env();

        var reply = await Fix(env).ShouldSucceed();

        env.Command.ProgressEdits.Head.ShouldBeSome()
            .Description.ShouldBe(DiagnosticsEmbeds.Reading);
        env.Command.ProgressEdits.Head.ShouldBeSome().Title.ShouldBe(FixEmbeds.Title);
        reply.File.ShouldBeSome().Name.ShouldBe("diagnostics-fix.md");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task A_failed_read_fails_with_nothing_written()
    {
        var env = FixGuild.Env();
        env.Settings.Fails<DiagnosticsIgnoreList>(FakeDiscord.Outage());

        (await Fix(env).ShouldFail()).ShouldBeOfType<Unavailable>();
        env.Discord.OverwriteChanges.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_a_mute_role_only_the_bots_overwrite_is_written_and_the_setup_is_left_by_hand()
    {
        var env = FixGuild.Env();
        env.Settings.Has(Guild, new ModerationConfig());

        var reply = await Fix(env).ShouldSucceed();

        env.Discord.OverwriteChanges.Map(change => change.Target).ShouldBe([FixGuild.Bot]);
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        reply.File.ShouldBeSome().Text.ShouldContain("No mute role is set.");
    }
}

public sealed class CreateMuteRoleTests
{
    private static Task<Fin<Reply>> Create(TestEnv env) =>
        env.Run(
            CreateMuteRole<CommandRuntime>.Run(
                ModeratorCall.Of(Slash("Mutes Create"), Call()).ShouldSucceed()
            )
        );

    [Fact]
    public async Task A_present_mute_role_is_refused_with_nothing_created()
    {
        var env = FixGuild.Env();

        (await Create(env).ShouldFail())
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                "<@&400> is already the mute role. Run `/Diagnostics Fix` to update its permissions, or `/Mutes Set` to "
                    + "choose another."
            );
        env.Discord.CreatedRoles.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_missing_or_unset_role_is_replaced_by_one_with_no_permissions_saved_by_the_moderator(
        bool set
    )
    {
        var env = FixGuild.Env();
        env.Settings.Has(
            Guild,
            set ? new ModerationConfig { MuteRole = new RoleId(555) } : new ModerationConfig()
        );

        await Create(env).ShouldSucceed();

        var (role, _) = env.Discord.CreatedRoles.ShouldHaveSingleItem();
        role.Name.ShouldBe("Muted");
        role.Permissions.ShouldBe(DiscordPermissions.None);
        var saved = env.Settings.Versions<ModerationConfig>(Guild).Last();
        saved.Document.MuteRole.ShouldBe(role.Id);
        saved
            .Provenance.ShouldBeOfType<Provenance.SetBy>()
            .Moderator.ShouldBe(new ModeratorId(Moderator.Value));
    }

    [Fact]
    public async Task The_fix_uses_the_new_role_though_the_layout_doesnt_hold_it_yet()
    {
        var env = FixGuild.Env();
        env.Settings.Has(Guild, new ModerationConfig());
        env.Discord.HidesCreatedRoles = true;

        var reply = await Create(env).ShouldSucceed();

        var role = env.Discord.CreatedRoles.ShouldHaveSingleItem().Role;
        env.Discord.OverwriteChanges.Map(change => change.Target)
            .ShouldContain(new OverwriteTarget.Role(role.Id));
        reply.Embed.Description.ShouldStartWith(
            $"Created <@&{role.Id.Value}> and saved it as the mute role."
        );
        reply.Embed.Title.ShouldBe(MuteEmbeds.CreateTitle);
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
    }

    [Fact]
    public async Task It_logs_the_role_before_fixes_writes_and_shows_three_steps_under_its_title()
    {
        var env = FixGuild.Env();
        env.Settings.Has(Guild, new ModerationConfig());

        await Create(env).ShouldSucceed();

        var entries = env.Journal.Entries.ToList();
        entries
            .IndexOf("guild log")
            .ShouldBeLessThan(entries.IndexOf("discord Discord.SetOverwrite"));
        env.GuildLog.Sent.Head.ShouldBeSome()
            .Message.Embeds.Single()
            .Description.ShouldStartWith($"<@{Moderator.Value}> created <@&");
        env.GuildLog.Sent.Count.ShouldBe(2);
        env.Command.ProgressEdits.Map(embed => embed.Description)
            .ShouldBe([
                CreateMuteRole.Creating,
                "Step 2 of 3: updating 1 channel…",
                ApplyFix.CheckingAgain,
            ]);
        env.Command.ProgressEdits.ForAll(embed => embed.Title == MuteEmbeds.CreateTitle)
            .ShouldBeTrue();
        env.Discord.OverwriteChanges.Head.ShouldBeSome()
            .Reason.ShouldStartWith("/Mutes Create, run by ");
    }

    [Fact]
    public async Task A_failed_save_says_so_with_no_log_and_no_writes()
    {
        var env = FixGuild.Env();
        env.Settings.Has(Guild, new ModerationConfig());
        env.Settings.WritesFail = FakeDiscord.Outage();

        var reply = await Create(env).ShouldSucceed();

        var role = env.Discord.CreatedRoles.ShouldHaveSingleItem().Role;
        reply.Embed.Description.ShouldBe(
            $"I made <@&{role.Id.Value}> but couldn't save it as the mute role. Run "
                + "`/Mutes Set` with it to try again."
        );
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        env.GuildLog.Sent.ShouldBeEmpty();
        env.Discord.OverwriteChanges.ShouldBeEmpty();
        env.Journal.Entries.ShouldNotContain("settings.read DiagnosticsIgnores");
    }

    [Fact]
    public async Task A_refused_create_fails_with_nothing_saved()
    {
        var env = FixGuild.Env();
        env.Settings.Has(Guild, new ModerationConfig());
        env.Discord.Fails(
            "Discord.CreateRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );
        var versions = env.Settings.Versions<ModerationConfig>(Guild).Count;

        (await Create(env).ShouldFail()).ShouldBeOfType<Forbidden>();
        env.Settings.Versions<ModerationConfig>(Guild).Count.ShouldBe(versions);
    }
}

public sealed class FixEmbedsTests
{
    private static readonly ChannelSnapshot _first = new(
        new ChannelId(1000),
        Guild,
        "general",
        DiscordChannelType.Text,
        None
    );

    private static readonly ChannelSnapshot _second = new(
        new ChannelId(1001),
        Guild,
        "chat",
        DiscordChannelType.Text,
        None
    );

    private static readonly GuildLayout _emptyLayout = new(Guild, [], [], TheBot);

    private static Seq<PartFindings> Found(int setup) =>
        [
            ModerationDiagnostics.Findings(
                _emptyLayout,
                new DiagnosticsResult(
                    [],
                    [],
                    [],
                    [],
                    toSeq(Enumerable.Repeat(new GuildFinding.MuteRoleMissing().As(), setup)),
                    []
                )
            ),
        ];

    /// <summary>An outcome with <paramref name="done" /> channels written and <paramref name="failed" /> refused.</summary>
    internal static FixOutcome Outcome(
        int done = 1,
        int failed = 0,
        int before = 2,
        int after = 0,
        bool outage = false
    )
    {
        var layout = _emptyLayout;

        static FixStep Step(ChannelSnapshot channel, FixReason purpose) =>
            new(
                channel,
                channel.Id,
                new OverwriteTarget.Member(BotId),
                Overwrite.None,
                Overwrite.None,
                [purpose]
            );

        var channels = Enumerable
            .Range(0, done + failed)
            .Select(index => new ChannelSnapshot(
                new ChannelId(1000 + (ulong)index),
                Guild,
                $"c{index}",
                DiscordChannelType.Text,
                None
            ))
            .ToArray();
        var results =
            toSeq(
                channels
                    .Take(done)
                    .SelectMany(channel =>
                        new StepResult[]
                        {
                            new StepResult.Done(Step(channel, ModerationFixReasons.BotOverwrite)),
                            new StepResult.Done(Step(channel, ModerationFixReasons.MuteRoleDeny)),
                        }
                    )
            )
            + toSeq(
                channels
                    .Skip(done)
                    .Select(channel =>
                        new StepResult.Failed(
                            Step(channel, ModerationFixReasons.BotOverwrite),
                            outage
                                ? FakeDiscord.Outage()
                                : FakeDiscord.MissingPermission(Guild, "Manage Roles")
                        ).As()
                    )
            );
        return new FixOutcome(
            layout,
            [ModerationDiagnostics.Rules(None, DiagnosticsIgnoreList.Empty)],
            Found(before),
            new FixPlan(
                toSeq(
                    channels.Select(channel => new PlannedEdit(
                        channel,
                        channel.Id,
                        new OverwriteTarget.Member(BotId),
                        Overwrite.None,
                        Overwrite.None,
                        [ModerationFixReasons.BotOverwrite]
                    ))
                ),
                []
            ),
            results,
            layout,
            Found(after),
            FixPlan.Empty
        );
    }

    [Fact]
    public void The_progress_wording()
    {
        ApplyFix.Updating(120).ShouldBe("Step 2 of 3: updating 120 channels…");
        ApplyFix.Updating(1).ShouldBe("Step 2 of 3: updating 1 channel…");
        ApplyFix.Updated(40, 120).ShouldBe("Updated 40 of 120 channels…");
        ApplyFix.CheckingAgain.ShouldBe("Step 3 of 3: checking again…");
    }

    [Fact]
    public void Everything_fixed_is_green_with_what_was_done()
    {
        var embed = FixEmbeds.Reply(Outcome(15, before: 4)).Embed;

        embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        embed.Description.ShouldBe(
            "**Fixed 4 of 4 problems.** I updated 15 channels so mutes and locks keep working:\n"
                + "- blocked muted members from posting in 15 channels\n"
                + "- made sure I can lock all 15 channels and still reply in them once they're locked"
        );
    }

    [Fact]
    public void Failures_and_problems_by_hand_are_yellow_and_point_at_the_report()
    {
        var embed = FixEmbeds.Reply(Outcome(1, 2, 4, 1)).Embed;

        embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        embed.Description.ShouldEndWith(
            "Couldn't update 2 channels. The other problem needs you. Both are in the "
                + "attached report."
        );
    }

    [Fact]
    public void An_outage_says_how_far_it_got_and_to_run_it_again() =>
        FixEmbeds
            .Reply(Outcome(1, 1, outage: true))
            .Embed.Description!.ShouldContain(
                "Discord stopped answering after I'd updated 1 of 2 channels. Run `/Diagnostics Fix` again later."
            );

    [Fact]
    public void Nothing_to_change_says_so()
    {
        var outcome = Outcome(0, before: 0) with { Plan = FixPlan.Empty };

        FixEmbeds.Reply(outcome).Embed.Description.ShouldBe(ModerationDiagnostics.NothingToChange);
        FixEmbeds
            .Reply(outcome with { Left = Found(1) })
            .Embed.Description.ShouldBe(
                ModerationDiagnostics.NothingToChange
                    + "\n\n1 problem needs you. See attached report for required manual fixes."
            );
    }

    [Fact]
    public void The_file_lists_what_changed_and_what_couldnt()
    {
        var text = FixEmbeds.Reply(Outcome(1, 1)).File.ShouldBeSome().Text!;

        text.ShouldStartWith("# Diagnostics fix\n\n");
        text.ShouldContain(
            "## What I changed\n\n**Block muted members from posting** (1 channel)\n\n"
        );
        text.ShouldContain(
            "## What I couldn't change\n\n- #1001: I need **Manage Roles** there.\n"
        );
        text.ShouldContain("## Still to do\n\n");
    }

    [Fact]
    public void The_mod_log_line_singular_plural_and_with_failures()
    {
        var call = FixGuild.TheCall;

        ApplyFix
            .Logged(call, FixEmbeds.Fix, Outcome(15, after: 1))
            .Message.Embeds.Single()
            .Description.ShouldBe(
                $"<@{Moderator.Value}> ran `/Diagnostics Fix`: updated 15 channels so mutes and locks keep "
                    + "working. 1 problem is left to fix by hand."
            );
        ApplyFix
            .Logged(call, FixEmbeds.Fix, Outcome(1, 2, after: 2))
            .Message.Embeds.Single()
            .Description.ShouldBe(
                $"<@{Moderator.Value}> ran `/Diagnostics Fix`: updated 1 channel so mutes and locks keep working; "
                    + "2 channels couldn't be updated. 2 problems are left to fix by hand."
            );
    }

    [Fact]
    public void The_audit_log_reason_names_the_command_and_who_ran_it() =>
        FixEmbeds
            .Reason(MuteEmbeds.Create, FixGuild.TheCall, [ModerationFixReasons.BotOverwrite])
            .ShouldBe(
                $"/Mutes Create, run by {TheModerator.User.Username.Value}: so mutes and locks work here."
            );
}
