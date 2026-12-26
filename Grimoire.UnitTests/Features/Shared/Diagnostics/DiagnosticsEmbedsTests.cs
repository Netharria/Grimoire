// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class RemediesTests
{
    private static readonly ChannelId _category = new(200);

    private static readonly DiscordPermissions _edits = new(
        DiscordPermission.ViewChannel,
        DiscordPermission.ManageRoles
    );

    private static readonly ChannelSnapshot _inside = new(
        new ChannelId(201),
        Some(TestGuild),
        "inside",
        DiscordChannelType.Text,
        Some(_category)
    );

    private static readonly ChannelSnapshot _text = new(
        General,
        Some(TestGuild),
        "general",
        DiscordChannelType.Text,
        None
    );

    private static readonly ChannelSnapshot _head = new(
        _category,
        Some(TestGuild),
        "staff",
        DiscordChannelType.Category,
        None
    );

    private static readonly ChannelSnapshot _voice = new(
        new ChannelId(300),
        Some(TestGuild),
        "voice",
        DiscordChannelType.Voice,
        None
    );

    [Fact]
    public void View_and_manage_roles_in_every_channel_is_automatic_whatever_else_is_missing() =>
        Remedies.ForBot([(_text, _edits), (_head, _edits)]).ShouldBe(new Remedy.Automatic());

    [Fact]
    public void Without_view_channel_it_must_be_granted_there() =>
        Remedies
            .ForBot([(_text, Only(DiscordPermission.ManageRoles))])
            .ShouldBe(new Remedy.GrantIn(General, [DiscordPermission.ViewChannel]));

    [Fact]
    public void With_view_but_without_manage_roles_that_must_be_granted() =>
        Remedies
            .ForBot([(_text, See)])
            .ShouldBe(new Remedy.GrantIn(General, [DiscordPermission.ManageRoles]));

    [Fact]
    public void Over_a_group_the_first_place_lacking_is_named_category_first() =>
        Remedies
            .ForBot([(_head, See), (_text, DiscordPermissions.None)])
            .ShouldBe(new Remedy.GrantIn(_category, [DiscordPermission.ManageRoles]));

    [Fact]
    public void A_voice_channel_also_needs_connect_before_manage_roles()
    {
        Remedies
            .ForBot([(_voice, See)])
            .ShouldBe(new Remedy.GrantIn(_voice.Id, [DiscordPermission.Connect]));
        Remedies
            .ForBot([(_voice, _edits | Only(DiscordPermission.Connect))])
            .ShouldBe(new Remedy.Automatic());
        Remedies.ForBot([(_text, _edits)]).ShouldBe(new Remedy.Automatic());
    }

    [Fact]
    public void A_server_grant_names_both_fixes_the_servers_and_the_channels()
    {
        Remedies
            .Text(
                new Remedy.GrantInServer(_inside.Id, DiscordPermission.Speak),
                Some(_inside),
                TextStyle.Markdown
            )
            .ShouldBe(
                "in **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Speak**, which covers every "
                    + "channel; or in this channel, open **Edit Channel > Permissions**, select my role, adding it with **+** "
                    + "if it isn't listed, and set **Manage Permissions** to allow (**✓**)."
            );
        Remedies
            .Text(
                new Remedy.GrantInServer(_category, DiscordPermission.Speak),
                Some(_inside),
                TextStyle.Markdown
            )
            .ShouldBe(
                "in **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Speak**, which covers every "
                    + "channel; or in <#200>, open **Edit Channel > Permissions**, select my role, adding it with **+** "
                    + "if it isn't listed, and set **Manage Permissions** to allow (**✓**). This channel is synced with it."
            );
    }

    [Fact]
    public void The_fix_text_for_each_remedy()
    {
        var subject = Some(_inside);
        Remedies
            .Text(new Remedy.Automatic(), subject, TextStyle.Markdown)
            .ShouldBe("run `/Diagnostics Fix`.");
        Remedies
            .Text(
                new Remedy.GrantIn(_inside.Id, [DiscordPermission.ManageRoles]),
                subject,
                TextStyle.Markdown
            )
            .ShouldBe(
                "in this channel, open **Edit Channel > Permissions**, select my role, adding it with **+** if it "
                    + "isn't listed, and set **Manage Permissions** to allow (**✓**)."
            );
        Remedies
            .Text(
                new Remedy.GrantIn(_category, [DiscordPermission.ViewChannel]),
                subject,
                TextStyle.Markdown
            )
            .ShouldBe(
                "in <#200>, open **Edit Channel > Permissions**, select my role, adding it with **+** if it isn't "
                    + "listed, and set **View Channel** to allow (**✓**). This channel is synced with it."
            );
        Remedies
            .Text(
                new Remedy.GrantIn(General, [DiscordPermission.ViewChannel]),
                subject,
                TextStyle.Markdown
            )
            .ShouldEndWith("It's synced with this channel's category, so I'd change it too.");
        Remedies
            .Text(new Remedy.AllowOrIgnore(_inside.Id), subject, TextStyle.Markdown)
            .ShouldBe(
                "in this channel, open **Edit Channel > Permissions**, select each role named, and set each "
                    + "permission named to neutral (**/**). If a role should keep posting, ignore it instead with "
                    + "`/Diagnostics Ignore`."
            );
        Remedies
            .Text(new Remedy.AllowOrIgnore(_category), subject, TextStyle.Markdown, LeakOf.Members)
            .ShouldBe(
                "in <#200>, open **Edit Channel > Permissions**, select each member named, and set each permission "
                    + "named to neutral (**/**). If they should keep posting, ignore them instead with "
                    + "`/Diagnostics Ignore`. This channel is synced with it."
            );
    }
}

public sealed class DiagnosticsEmbedsTests
{
    private static readonly Seq<string> _twoChanges =
    [
        "block muted members from posting in 7 channels",
        "make sure I can lock all 15 channels and still reply in them once they're locked",
    ];

    private static DiagnosticsSection Section(
        int problems,
        int automatic,
        string summary = "No problems found."
    ) => new(Module.Moderation, problems, automatic, [], summary, "Details\n");

    private static Diagnosis Of(params DiagnosticsSection[] sections) => Of(sections[0], 0);

    /// <summary>A report of one section, with a plan that changes <paramref name="channels" /> channels.</summary>
    private static Diagnosis Of(DiagnosticsSection section, int channels) =>
        new(
            Guild([]),
            [new ModuleDiagnosis(section, section)],
            [],
            new FixPlan(
                toSeq(
                    Enumerable
                        .Range(0, channels)
                        .Select(index => new PlannedEdit(
                            new ChannelSnapshot(
                                new ChannelId(1000 + (ulong)index),
                                Some(TestGuild),
                                $"c{index}",
                                DiscordChannelType.Text,
                                None
                            ),
                            new ChannelId(1000 + (ulong)index),
                            new OverwriteTarget.Member(BotUser),
                            Overwrite.None,
                            Overwrite.None,
                            [ModerationFixReasons.BotOverwrite]
                        ))
                ),
                []
            )
        );

    [Fact]
    public void The_progress_wording()
    {
        GuildDiagnostics
            .Checking(512, 87)
            .ShouldBe("Step 2 of 3: checking 512 channels and 87 roles…");
        GuildDiagnostics.Checking(1, 1).ShouldBe("Step 2 of 3: checking 1 channel and 1 role…");
        DiagnosticsParts.Checked(200, 512).ShouldBe("Checked 200 of 512 channels…");
    }

    [Fact]
    public void A_healthy_report_is_green_with_each_section_under_its_heading()
    {
        var embed = CheckDiagnostics.Summary(Of(Section(0, 0)));

        embed.Title.ShouldBe("Server diagnostics");
        embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        embed.Description.ShouldBe("### Moderation\nNo problems found.");
    }

    [Fact]
    public void A_healthy_report_says_what_fix_would_still_update_as_a_list() =>
        CheckDiagnostics
            .Summary(Of(Section(0, 0) with { FixChanges = _twoChanges }, 15))
            .Description.ShouldBe(
                "### Moderation\nNo problems found.\n\n`/Diagnostics Fix` would still update 15 "
                    + "channels, so mutes and locks keep working if permissions change later:\n"
                    + "- block muted members from posting in 7 channels\n"
                    + "- make sure I can lock all 15 channels and still reply in them once they're locked"
            );

    [Fact]
    public void Problems_make_it_yellow_and_say_what_fix_fixes_then_what_it_would_update_then_what_is_left()
    {
        var embed = CheckDiagnostics.Summary(
            Of(Section(3, 1, "lines") with { FixChanges = _twoChanges }, 15)
        );

        embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        embed.Description.ShouldBe(
            "### Moderation\nlines\n\n**`/Diagnostics Fix` can fix 1 of 3 problems.** It would "
                + "update 15 channels so mutes and locks keep working:\n"
                + "- block muted members from posting in 7 channels\n"
                + "- make sure I can lock all 15 channels and still reply in them once they're locked\n"
                + "\nThe other 2 need you. See attached report for required manual fixes."
        );
    }

    [Fact]
    public void Problems_fix_resolves_entirely_point_at_the_report_for_the_channels() =>
        CheckDiagnostics
            .Summary(Of(Section(1, 1, "lines") with { FixChanges = _twoChanges }, 15))
            .Description.ShouldEndWith("\nThe attached report lists every channel.");

    [Fact]
    public void Problems_fix_cant_resolve_still_list_what_it_would_update() =>
        CheckDiagnostics
            .Summary(Of(Section(2, 0, "lines") with { FixChanges = _twoChanges }, 15))
            .Description.ShouldStartWith(
                "### Moderation\nlines\n\n`/Diagnostics Fix` can't fix these problems. It would "
                    + "update 15 channels so mutes and locks keep working:\n"
            );

    [Fact]
    public void Problems_only_by_hand_with_nothing_for_fix_say_so() =>
        CheckDiagnostics
            .Summary(Of(Section(2, 0, "lines")))
            .Description.ShouldBe(
                "### Moderation\nlines\n\nSee attached report for required manual fixes."
            );

    [Fact]
    public void A_summary_of_exactly_the_limit_is_not_cut() =>
        CheckDiagnostics
            .Summary(Of(Section(0, 0, new string('x', 4000 - "### Moderation\n".Length))))
            .Description!.ShouldNotEndWith("...");

    [Fact]
    public void A_skipped_module_is_named()
    {
        var diagnosis = new Diagnosis(Guild([]), [], [Module.Moderation], FixPlan.Empty);

        CheckDiagnostics
            .Summary(diagnosis)
            .Description!.ShouldBe("Moderation is off, so its checks were skipped.");
        CheckDiagnostics.Summary(diagnosis).Color!.Value.ShouldBe(GrimoireColor.Green);
    }

    [Fact]
    public void The_markdown_file_has_the_summary_then_the_details() =>
        CheckDiagnostics
            .Report(Of(Section(1, 0, "lines")))
            .File.ShouldBeSome()
            .ShouldBe(
                new ReplyFile(
                    "server-diagnostics.md",
                    "# Server diagnostics\n\n## Moderation\nlines\n\nSee attached report for required manual fixes.\n\nDetails\n"
                )
            );

    [Fact]
    public void A_long_summary_is_cut() =>
        CheckDiagnostics
            .Summary(Of(Section(1, 0, new string('x', 5000))))
            .Description!.Length.ShouldBe(4000);

    [Fact]
    public void An_empty_list_shows_none_for_both()
    {
        var embed = ViewDiagnosticsIgnores.View([], []).Embed;

        embed
            .Fields!.Select(field => (field.Name, field.Value))
            .ShouldBe([("Roles", "None"), ("Members", "None")]);
    }

    [Fact]
    public void A_long_list_splits_between_mentions_into_continued_fields_and_pages()
    {
        var reply = ViewDiagnosticsIgnores.View(
            toSeq(
                Enumerable
                    .Range(0, 400)
                    .Select(index => new RoleId(100_000_000_000_000_000 + (ulong)index))
            ),
            []
        );
        var fields = reply.Embed.Cons(reply.FollowUps).Bind(embed => toSeq(embed.Fields!)).ToSeq();

        fields.Head.Map(field => field.Name ?? "").ShouldBe(Some("Roles"));
        fields.Exists(field => field.Name == "Roles (continued)").ShouldBeTrue();
        fields.ForAll(field => field.Value!.Length <= 1024).ShouldBeTrue();
        reply.FollowUps.IsEmpty.ShouldBeFalse();
        reply
            .Embed.Cons(reply.FollowUps)
            .ForAll(embed =>
                embed.Fields!.Sum(field => field.Name!.Length + field.Value!.Length) <= 5500
            )
            .ShouldBeTrue();
        reply
            .Embed.Fields!.Sum(field => field.Name!.Length + field.Value!.Length)
            .ShouldBeGreaterThan(4000);
        fields
            .Filter(field => field.Name!.StartsWith("Roles", StringComparison.Ordinal))
            .Fold(0, (count, field) => count + field.Value!.Split(' ').Length)
            .ShouldBe(400);
    }
}
