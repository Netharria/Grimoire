// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class RemediesTests
{
    private static readonly ChannelId Category = new(200);
    private static readonly DiscordPermissions Edits = new(DiscordPermission.ViewChannel, DiscordPermission.ManageRoles);
    private static readonly ChannelSnapshot Inside = new(new ChannelId(201), Some(TestGuild), "inside",
        DiscordChannelType.Text, Some(Category));

    [Fact]
    public void View_and_manage_roles_in_every_channel_is_automatic_whatever_else_is_missing()
        => Remedies.ForBot([(General, Edits), (Category, Edits)]).ShouldBe(new Remedy.Automatic());

    [Fact]
    public void Without_view_channel_it_must_be_granted_there()
        => Remedies.ForBot([(General, Only(DiscordPermission.ManageRoles))])
            .ShouldBe(new Remedy.GrantIn(General, DiscordPermission.ViewChannel));

    [Fact]
    public void With_view_but_without_manage_roles_that_must_be_granted()
        => Remedies.ForBot([(General, See)]).ShouldBe(new Remedy.GrantIn(General, DiscordPermission.ManageRoles));

    [Fact]
    public void Over_a_group_the_first_place_lacking_is_named_category_first()
        => Remedies.ForBot([(Category, See), (General, DiscordPermissions.None)])
            .ShouldBe(new Remedy.GrantIn(Category, DiscordPermission.ManageRoles));

    [Fact]
    public void The_fix_text_for_each_remedy()
    {
        var subject = Some(Inside);
        Remedies.Text(new Remedy.Automatic(), subject, TextStyle.Markdown).ShouldBe("run `/Diagnostics Fix`.");
        Remedies.Text(new Remedy.GrantIn(Inside.Id, DiscordPermission.ManageRoles), subject, TextStyle.Markdown)
            .ShouldBe("give my role **Manage Roles** in this channel's permissions, or remove the deny that takes it away.");
        Remedies.Text(new Remedy.GrantIn(Category, DiscordPermission.ViewChannel), subject, TextStyle.Markdown)
            .ShouldBe("give my role **View Channel** in <#200>'s permissions, or remove the deny that takes it away. "
                      + "This channel is synced with it.");
        Remedies.Text(new Remedy.GrantIn(General, DiscordPermission.ViewChannel), subject, TextStyle.Markdown)
            .ShouldEndWith("It's synced with this channel's category, so I'd change it too.");
        Remedies.Text(new Remedy.AllowOrIgnore(Inside.Id), subject, TextStyle.Markdown)
            .ShouldBe("remove the allow for those roles in this channel, or ignore the roles if that is intended.");
        Remedies.Text(new Remedy.AllowOrIgnore(Category), subject, TextStyle.Markdown, LeakOf.Members)
            .ShouldBe("remove their overwrite in <#200>, or ignore them. This channel is synced with it.");
    }
}

public sealed class DiagnosticsEmbedsTests
{
    private static DiagnosticsSection Section(int problems, int automatic, string summary = "No problems found.") =>
        new(Module.Moderation, problems, automatic, [], summary, "Details\n");

    private static Diagnosis Of(params DiagnosticsSection[] sections) =>
        new(Guild([]), toSeq(sections.Select(section => new ModuleDiagnosis(section, section))), [], FixPlan.Empty);

    [Fact]
    public void The_progress_wording()
    {
        DiagnosticsEmbeds.Checking(512, 87).ShouldBe("Step 2 of 3: checking 512 channels and 87 roles…");
        DiagnosticsEmbeds.Checking(1, 1).ShouldBe("Step 2 of 3: checking 1 channel and 1 role…");
        DiagnosticsEmbeds.Checked(200, 512).ShouldBe("Checked 200 of 512 channels…");
    }

    [Fact]
    public void A_healthy_report_is_green_with_each_section_under_its_heading()
    {
        var embed = DiagnosticsEmbeds.Summary(Of(Section(0, 0)));

        embed.Title.ShouldBe("Server diagnostics");
        embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        embed.Description.ShouldBe("### Moderation\nNo problems found.");
    }

    [Fact]
    public void A_healthy_report_says_what_fix_would_still_add()
        => DiagnosticsEmbeds.Summary(Of(Section(0, 0) with
            {
                FixChanges = ["stop muted members posting in 8 channels",
                    "make sure I can lock 3 channels and still reply in them once they're locked"]
            }))
            .Description.ShouldEndWith("`/Diagnostics Fix` would still stop muted members posting in 8 channels and make "
                                       + "sure I can lock 3 channels and still reply in them once they're locked, so a "
                                       + "later change can't open a leak.");

    [Fact]
    public void Problems_make_it_yellow_and_say_what_fix_can_do_and_what_is_left()
    {
        var embed = DiagnosticsEmbeds.Summary(Of(Section(16, 11, "lines") with
        {
            FixChanges = ["stop muted members posting in 20 channels",
                "make sure I can lock 9 channels and still reply in them once they're locked"],
            FixChannels = 23,
            Also = "8 of them have no leak yet; the deny keeps a later change from opening one."
        }));

        embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        embed.Description.ShouldBe("### Moderation\nlines\n\n**`/Diagnostics Fix` can fix 11 of 16 problems,** by "
                                   + "changing 23 channels: it would stop muted members posting in 20 channels, and "
                                   + "make sure I can lock 9 channels and still reply in them once they're locked. 8 "
                                   + "of them have no leak yet; the deny keeps a later change from opening one. The "
                                   + "other 5 need you: see the attached report.");
    }

    [Fact]
    public void Problems_only_by_hand_with_nothing_for_fix_say_so()
        => DiagnosticsEmbeds.Summary(Of(Section(2, 0, "lines"))).Description
            .ShouldBe("### Moderation\nlines\n\nThey need you: see the attached report.");

    [Fact]
    public void Problems_fix_cant_resolve_with_changes_it_would_still_make_say_both()
        => DiagnosticsEmbeds.Summary(Of(Section(2, 0, "lines") with
            {
                FixChanges = ["make sure I can lock 1 channel and still reply in it once it's locked"], FixChannels = 1,
                Also = "Also this."
            }))
            .Description.ShouldBe("### Moderation\nlines\n\n`/Diagnostics Fix` can't fix these problems, but would change "
                                  + "1 channel: it would make sure I can lock 1 channel and still reply in it once it's "
                                  + "locked. Also this. They need you: see the attached report.");

    [Fact]
    public void Problems_fix_resolves_entirely_point_at_the_report_for_the_channels()
        => DiagnosticsEmbeds.Summary(Of(Section(1, 1, "lines") with
            {
                FixChanges = ["stop muted members posting in 1 channel"], FixChannels = 1
            }))
            .Description.ShouldBe("### Moderation\nlines\n\n**`/Diagnostics Fix` can fix 1 of 1 problem,** by changing 1 "
                                  + "channel: it would stop muted members posting in 1 channel. The attached report "
                                  + "lists every channel.");

    [Fact]
    public void A_summary_of_exactly_the_limit_is_not_cut()
        => DiagnosticsEmbeds.Summary(Of(Section(0, 0, new string('x', 4000 - "### Moderation\n".Length))))
            .Description!.ShouldNotEndWith("...");

    [Fact]
    public void A_skipped_module_is_named()
    {
        var diagnosis = new Diagnosis(Guild([]), [], [Module.Moderation], FixPlan.Empty);

        DiagnosticsEmbeds.Summary(diagnosis).Description!.ShouldBe("Moderation is off, so its checks were skipped.");
        DiagnosticsEmbeds.Summary(diagnosis).Color!.Value.ShouldBe(GrimoireColor.Green);
    }

    [Fact]
    public void The_file_has_the_plain_summary_then_the_details()
        => DiagnosticsEmbeds.Report(Of(Section(1, 0, "lines"))).File.ShouldBeSome()
            .ShouldBe(new ReplyFile("server-diagnostics.txt",
                "Server diagnostics\n==================\n## Moderation\nlines\n\nThey need you: see the attached "
                + "report.\n\nDetails\n"));

    [Fact]
    public void A_long_summary_is_cut()
        => DiagnosticsEmbeds.Summary(Of(Section(1, 0, new string('x', 5000)))).Description!.Length.ShouldBe(4000);

    [Fact]
    public void The_ignore_replies_are_singular_or_plural_and_count_what_was_skipped()
    {
        DiagnosticsEmbeds.Changed([new DiagnosticsTarget.Role(new RoleId(20))], true, 0)
            .ShouldBe("<@&20> is now ignored by the diagnostics.");
        DiagnosticsEmbeds.Changed([new DiagnosticsTarget.Role(new RoleId(20)), new DiagnosticsTarget.Member(new UserId(30))],
                false, 1)
            .ShouldBe("<@&20> <@30> are no longer ignored by the diagnostics.\nSkipped 1 item(s) that are not roles or "
                      + "members.");
    }

    [Fact]
    public void A_deleted_roles_log_line()
        => DiagnosticsEmbeds.RoleDeleted(new RoleId(20), "Helpers")
            .ShouldBe("The role **Helpers** (`20`) was deleted, so it is no longer ignored by the diagnostics.");

    [Fact]
    public void An_empty_list_shows_none_for_both()
    {
        var embed = DiagnosticsEmbeds.View([], []).Embed;

        embed.Fields!.Select(field => (field.Name, field.Value)).ShouldBe([("Roles", "None"), ("Members", "None")]);
    }

    [Fact]
    public void A_long_list_splits_between_mentions_into_continued_fields_and_pages()
    {
        var reply = DiagnosticsEmbeds.View(toSeq(Enumerable.Range(0, 400).Select(index => new RoleId(100_000_000_000_000_000 + (ulong)index))), []);
        var fields = reply.Embed.Cons(reply.FollowUps).Bind(embed => toSeq(embed.Fields!)).ToSeq();

        fields.Head.Map(field => field.Name ?? "").ShouldBe(Some("Roles"));
        fields.Exists(field => field.Name == "Roles (continued)").ShouldBeTrue();
        fields.ForAll(field => field.Value!.Length <= 1024).ShouldBeTrue();
        reply.FollowUps.IsEmpty.ShouldBeFalse();
        reply.Embed.Cons(reply.FollowUps).ForAll(embed => embed.Fields!.Sum(field => field.Name!.Length + field.Value!.Length) <= 5500)
            .ShouldBeTrue();
        reply.Embed.Fields!.Sum(field => field.Name!.Length + field.Value!.Length).ShouldBeGreaterThan(4000);
        fields.Filter(field => field.Name!.StartsWith("Roles", StringComparison.Ordinal))
            .Fold(0, (count, field) => count + field.Value!.Split(' ').Length).ShouldBe(400);
    }
}
