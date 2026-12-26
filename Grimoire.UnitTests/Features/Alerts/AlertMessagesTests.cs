// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Utilities;

namespace Grimoire.UnitTests.Features.Alerts;

/// <summary>The urgent post's text: the header, the exception block and the 2,000-character fit.</summary>
public sealed class UrgentMessageTests
{
    private static string Text(Alert alert, int repeats = 0, string? traceUrl = null) =>
        AlertMessages.Urgent(alert, repeats, Optional(traceUrl));

    private static Alert Urgent(string message = "it broke", Exception? exception = null) =>
        AlertTestHelpers.Urgent(AlertType.UnhandledException, null, message, exception);

    [Fact]
    public void The_header_names_the_type_discriminator_guild_and_repeats() =>
        Text(
                AlertTestHelpers.Urgent(AlertType.SlowCommand, "level") with
                {
                    Guild = new GuildId(5),
                },
                3
            )
            .ShouldStartWith(
                "**[URGENT]** SlowCommand `level` (guild 5) — repeated 3 more times since the last alert\n"
            );

    [Fact]
    public void One_repeat_is_in_the_singular() =>
        Text(Urgent(), 1).ShouldContain("repeated 1 more time since the last alert");

    [Fact]
    public void An_exception_is_shown_in_a_code_block_after_the_message()
    {
        var text = Text(
            Urgent(exception: AlertTestHelpers.Thrown(() => new InvalidOperationException("outer")))
        );

        text.ShouldStartWith("**[URGENT]** UnhandledException\nit broke\n```\nouter");
        text.ShouldEndWith("\n```");
    }

    [Fact]
    public void Inner_exception_messages_are_listed_outermost_first()
    {
        var text = Text(
            Urgent(
                exception: AlertTestHelpers.Thrown(() =>
                    new InvalidOperationException(
                        "outer",
                        new ArgumentException("middle", new TimeoutException("inner"))
                    )
                )
            )
        );

        text.IndexOf("outer", StringComparison.Ordinal)
            .ShouldBeLessThan(text.IndexOf("middle", StringComparison.Ordinal));
        text.IndexOf("middle", StringComparison.Ordinal)
            .ShouldBeLessThan(text.IndexOf("inner", StringComparison.Ordinal));
    }

    [Fact]
    public void Frames_outside_grimoire_are_left_out_and_ours_are_file_and_line()
    {
        var exception = Thrown(() => int.Parse("not a number", CultureInfo.InvariantCulture));

        var text = Text(Urgent(exception: exception));

        text.ShouldNotContain("System.Number");
        text.ShouldContain("AlertMessagesTests.cs\" line ");
        text.ShouldNotContain("   at ");
    }

    [Fact]
    public void A_code_fence_in_the_exception_cant_end_the_block()
    {
        var text = Text(
            Urgent(exception: new InvalidOperationException("bad ```sql\nDROP\n``` input"))
        );

        text.ShouldContain("````\nbad ```sql\nDROP\n``` input");
        text.ShouldEndWith("\n````");
    }

    [Fact]
    public void A_trace_link_follows_the_message_when_the_alert_has_a_trace() =>
        Text(Urgent() with { TraceId = new string('a', 32) }, traceUrl: "https://t/{traceId}")
            .ShouldBe(
                $"**[URGENT]** UnhandledException\nit broke\n[View trace](<https://t/{new string('a', 32)}>)"
            );

    [Fact]
    public void A_random_error_id_gets_no_link() =>
        Text(Urgent() with { TraceId = "abc" }, traceUrl: "https://t/{traceId}")
            .ShouldNotContain("View trace");

    [Fact]
    public void A_post_of_exactly_2000_characters_is_not_cut()
    {
        const string header = "**[URGENT]** UnhandledException\n";
        var text = Text(Urgent(new string('x', AlertMessages.MessageLimit - header.Length)));

        text.Length.ShouldBe(AlertMessages.MessageLimit);
        text.ShouldEndWith("x");
    }

    [Fact]
    public void A_long_message_is_cut_to_2000_characters_ending_in_an_ellipsis()
    {
        var text = Text(Urgent(new string('x', 5000)));

        text.Length.ShouldBe(AlertMessages.MessageLimit);
        text.ShouldEndWith("x…");
    }

    [Fact]
    public void A_long_exception_is_cut_first_and_its_block_stays_closed()
    {
        var text = Text(Urgent(exception: new InvalidOperationException(new string('x', 5000))));

        text.Length.ShouldBe(AlertMessages.MessageLimit);
        text.ShouldContain("**[URGENT]** UnhandledException\nit broke\n```\nxxx");
        text.ShouldEndWith("x…\n```");
    }

    [Fact]
    public void A_long_message_and_exception_leave_the_message_cut_and_no_open_block()
    {
        var text = Text(
            Urgent(new string('m', 3000), new InvalidOperationException(new string('x', 3000)))
        );

        text.Length.ShouldBe(AlertMessages.MessageLimit);
        (text.Split("```").Length % 2).ShouldBe(1);
    }

    [Fact]
    public void An_unthrown_exception_is_its_message_alone() =>
        Text(Urgent(exception: new InvalidOperationException("outer")))
            .ShouldEndWith("\nit broke\n" + MarkdownText.Fence("outer\n\n").TrimEnd('\n'));

    [Fact]
    public void Each_of_our_frames_is_its_quoted_file_and_line()
    {
        var text = Text(
            Urgent(exception: Thrown(() => int.Parse("x", CultureInfo.InvariantCulture)))
        );

        text.Split('\n')
            .ShouldContain(line =>
                Regex.IsMatch(line, "^\"/[^ ]*AlertMessagesTests\\.cs\" line \\d+$")
            );
    }

    [Fact]
    public void A_long_message_with_a_trace_link_fits_and_keeps_the_link()
    {
        var text = Text(
            Urgent(new string('x', 5000)) with
            {
                TraceId = new string('a', 32),
            },
            traceUrl: "https://t/{traceId}"
        );

        text.Length.ShouldBe(AlertMessages.MessageLimit);
        text.ShouldEndWith($"…\n[View trace](<https://t/{new string('a', 32)}>)");
    }

    [Fact]
    public void Every_length_of_exception_fits_with_its_block_closed()
    {
        foreach (var length in Enumerable.Range(1890, 120))
        {
            var text = Text(
                Urgent(exception: new InvalidOperationException(new string('x', length)))
            );

            text.Length.ShouldBeLessThanOrEqualTo(AlertMessages.MessageLimit);
            text.ShouldEndWith("\n```");
        }
    }

    [Fact]
    public void Every_length_of_message_with_an_exception_fits()
    {
        foreach (var length in Enumerable.Range(1940, 70))
            Text(Urgent(new string('m', length), new InvalidOperationException("boom")))
                .Length.ShouldBeLessThanOrEqualTo(AlertMessages.MessageLimit);
    }

    [Fact]
    public void A_message_that_leaves_room_for_only_an_ellipsis_shows_the_block_as_one() =>
        Text(Urgent(new string('m', 1958), new InvalidOperationException("boom")))
            .ShouldEndWith("m\n```\n…\n```", Case.Sensitive);

    [Fact]
    public void A_message_that_leaves_no_room_drops_the_exception_block() =>
        Text(Urgent(new string('m', 1960), new InvalidOperationException("boom")))
            .ShouldNotContain("```");

    [Fact]
    public void The_longest_exception_that_fits_is_not_cut()
    {
        var uncut = Enumerable
            .Range(1, 2000)
            .Select(length =>
                Text(Urgent(exception: new InvalidOperationException(new string('x', length))))
            )
            .Last(text => !text.Contains('…', StringComparison.Ordinal));

        uncut.Length.ShouldBe(AlertMessages.MessageLimit);
    }

    private static Exception Thrown(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The action did not throw.");
    }
}

/// <summary>The daily report: the embed's entries, its title and footer, and the Markdown file.</summary>
public sealed class WarningReportTests
{
    private static readonly DateOnly _date = new(2026, 12, 21);
    private static readonly DateTimeOffset _seen = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);

    private static WarningOccurrence Occurrence(
        int count,
        AlertType type = AlertType.GuildIssue,
        string? discriminator = "audit-log.forbidden",
        string sample = "the sample",
        params ulong[] guilds
    ) =>
        new(
            count,
            AlertKey.Of(type, Optional(discriminator), None),
            type,
            Optional(discriminator),
            None,
            AlertTestHelpers.Count(count),
            _seen,
            _seen,
            sample,
            toSeq(guilds).Map(id => new GuildId(id)),
            new AlertState.Unreported()
        );

    [Fact]
    public void The_title_carries_the_date_and_the_footer_counts_kinds_and_occurrences()
    {
        var (embed, shown) = AlertMessages.ReportEmbed(
            [Occurrence(3), Occurrence(1, AlertType.SlowCommand, "ban")],
            _date
        );

        embed.Title.ShouldBe("Daily warning report, 2026-12-21");
        embed.Footer!.Text.ShouldBe("2 kinds of warning, 4 in all");
        shown.ShouldBe(2);
    }

    [Fact]
    public void One_kind_is_in_the_singular() =>
        AlertMessages
            .ReportEmbed([Occurrence(1)], _date)
            .Embed.Footer!.Text.ShouldBe("1 kind of warning, 1 in all");

    [Fact]
    public void An_entry_shows_the_discriminator_as_code_and_its_guilds()
    {
        var description = AlertMessages
            .ReportEmbed([Occurrence(3, guilds: [1, 2])], _date)
            .Embed.Description!;

        description.ShouldStartWith("**3×** GuildIssue `audit-log.forbidden`\nLast <t:");
        description.ShouldContain(" · 2 guilds\n> the sample");
    }

    [Fact]
    public void Entries_are_most_frequent_first()
    {
        var description = AlertMessages
            .ReportEmbed([Occurrence(1, AlertType.SlowCommand, "ban"), Occurrence(9)], _date)
            .Embed.Description!;

        description
            .IndexOf("**9×**", StringComparison.Ordinal)
            .ShouldBeLessThan(description.IndexOf("**1×**", StringComparison.Ordinal));
    }

    [Fact]
    public void A_long_sample_is_cut_in_the_embed() =>
        AlertMessages
            .ReportEmbed([Occurrence(1, sample: new string('s', 400))], _date)
            .Embed.Description!.ShouldContain(new string('s', 149) + "…");

    [Fact]
    public void Past_fifteen_kinds_the_rest_are_in_the_attached_file()
    {
        var many = toSeq(
            Enumerable.Range(1, 20).Select(i => Occurrence(i, discriminator: $"d{i}"))
        );

        var message = AlertMessages.Report(many, _date);

        message
            .Embeds.ShouldHaveSingleItem()
            .Description.ShouldEndWith("…and 5 more, in the attached file.");
        message.Files.ShouldHaveSingleItem().FileName.ShouldBe("warning-report-2026-12-21.md");
    }

    [Fact]
    public void A_report_that_fits_has_no_file() =>
        AlertMessages.Report([Occurrence(1)], _date).Files.ShouldBeEmpty();

    [Fact]
    public void The_file_has_every_warning_with_its_sample_fenced()
    {
        var report = AlertMessages.FullReport(
            [Occurrence(2, sample: "a ``` b", guilds: [4])],
            _date
        );

        report.ShouldStartWith(
            "# Daily warning report, 2026-12-21\n\n## 2× GuildIssue `audit-log.forbidden`\n\n"
        );
        report.ShouldContain("- Guilds: 4\n");
        report.ShouldContain("````\na ``` b\n````\n");
    }

    [Fact]
    public void The_file_is_utf8_markdown()
    {
        var many = toSeq(
            Enumerable.Range(1, 20).Select(i => Occurrence(i, discriminator: $"d{i}"))
        );
        var file = AlertMessages.Report(many, _date).Files.ShouldHaveSingleItem();

        using var reader = new StreamReader(file.Stream, Encoding.UTF8);
        reader.ReadToEnd().ShouldStartWith("# Daily warning report");
    }

    [Fact]
    public void A_report_that_fits_has_no_more_line() =>
        AlertMessages
            .ReportEmbed([Occurrence(2), Occurrence(1, discriminator: "other")], _date)
            .Embed.Description!.ShouldNotContain("more, in the attached file");

    [Fact]
    public void An_entry_shows_when_it_was_last_seen_and_one_guild() =>
        AlertMessages
            .ReportEmbed([Occurrence(1, guilds: [1])], _date)
            .Embed.Description!.ShouldContain(
                $"\nLast <t:{_seen.ToUnixTimeSeconds()}:R> · 1 guild\n> the sample"
            );

    [Fact]
    public void An_entry_without_a_discriminator_is_its_type_alone_and_shows_its_exception_type()
    {
        var occurrence = Occurrence(1, AlertType.SlowCommand, null) with
        {
            ExceptionType = ExceptionTypeName.Of(new InvalidOperationException()),
        };

        AlertMessages
            .ReportEmbed([occurrence], _date)
            .Embed.Description!.ShouldStartWith(
                "**1×** SlowCommand (`System.InvalidOperationException`)\nLast <t:"
            );
    }

    [Fact]
    public void Fifteen_long_entries_stop_before_the_description_limit()
    {
        var longOnes = toSeq(
            Enumerable
                .Range(1, 15)
                .Select(i =>
                    Occurrence(
                        i,
                        discriminator: new string('d', 98) + $"{i:D2}",
                        sample: new string('s', 400)
                    ) with
                    {
                        ExceptionType = ExceptionTypeName.FromDatabase(
                            new string('e', ExceptionTypeName.MaxLength)
                        ),
                    }
                )
        );

        var (embed, shown) = AlertMessages.ReportEmbed(longOnes, _date);

        shown.ShouldBeLessThan(15);
        embed.Description!.Length.ShouldBeLessThanOrEqualTo(4096);
        embed.Description.ShouldEndWith($"…and {15 - shown} more, in the attached file.");
    }

    [Fact]
    public void The_file_lists_each_warnings_times()
    {
        var report = AlertMessages.FullReport([Occurrence(1)], _date);

        report.ShouldContain(
            "- First seen: 2026-12-20 08:00:00Z\n- Last seen: 2026-12-20 08:00:00Z\n"
        );
    }

    [Fact]
    public void A_samples_line_breaks_become_spaces() =>
        AlertMessages
            .ReportEmbed([Occurrence(1, sample: "line one\nline two")], _date)
            .Embed.Description!.ShouldContain("> line one line two", Case.Sensitive);

    [Fact]
    public void The_files_guilds_are_separated_by_commas() =>
        AlertMessages
            .FullReport([Occurrence(1, guilds: [4, 5])], _date)
            .ShouldContain("- Guilds: 4, 5\n");

    [Fact]
    public void Long_entries_of_every_size_stay_within_the_description_limit()
    {
        foreach (var length in Enumerable.Range(20, 81))
        {
            var entries = toSeq(
                Enumerable
                    .Range(1, 15)
                    .Select(i =>
                        Occurrence(
                            i,
                            discriminator: new string('d', length) + $"{i:D2}",
                            sample: new string('s', 400)
                        ) with
                        {
                            ExceptionType = ExceptionTypeName.FromDatabase(
                                new string('e', ExceptionTypeName.MaxLength)
                            ),
                        }
                    )
            );

            AlertMessages
                .ReportEmbed(entries, _date)
                .Embed.Description!.Length.ShouldBeLessThanOrEqualTo(4096);
        }
    }
}
