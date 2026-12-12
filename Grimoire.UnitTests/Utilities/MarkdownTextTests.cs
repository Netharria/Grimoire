// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Utilities;

namespace Grimoire.UnitTests.Utilities;

public sealed class MarkdownTextTests
{
    [Fact]
    public void Escape_shows_markdown_characters_as_typed_and_keeps_one_line()
        => MarkdownText.Escape("# a *b* _c_ `d` ~e~ |f| <g> [h]\nnext")
            .ShouldBe(@"\# a \*b\* \_c\_ \`d\` \~e\~ \|f\| \<g\> \[h\] next");

    [Fact]
    public void Fence_puts_text_in_a_code_block_longer_than_any_backticks_inside()
    {
        MarkdownText.Fence("plain").ShouldBe("```\nplain\n```\n");
        MarkdownText.Fence("has ``` inside").ShouldBe("````\nhas ``` inside\n````\n");
        MarkdownText.Fence("ends with a line\n").ShouldBe("```\nends with a line\n```\n");
    }

    [Fact]
    public void Table_fills_rows_with_an_empty_header_and_pads_the_last_row()
        => MarkdownText.Table(["a", "b", "c", "d"], 3)
            .ShouldBe("|   |   |   |\n|---|---|---|\n| a | b | c |\n| d |  |  |\n");
}

public sealed class BulkMessageLogFileTests
{
    private static BulkMessageDeletedEvent.MessageDto Message(string? username, string content, params string[] attachments)
        => new()
        {
            UserId = new UserId(7), Username = username is null ? null : Username.Create(username),
            MessageId = new MessageId(9), Content = MessageContent.Create(content).ShouldSucceed(), Attachments = attachments
        };

    [Fact]
    public void Each_message_is_named_then_shown_exactly_in_a_code_block()
        => BulkMessageDeletedEvent.BulkMessageLogFile([Message("mo_d", "# not a heading\n```code```", "https://cdn.test/a.png")])
            .ShouldBe("# Bulk message delete\n\n1 message\n\n"
                      + "**mo\\_d** (`7`) · message `9`\n\n````\n# not a heading\n```code```\n````\n"
                      + "\nAttachments:\n\n- <https://cdn.test/a.png>\n\n");

    [Fact]
    public void An_author_without_history_is_unknown()
        => BulkMessageDeletedEvent.BulkMessageLogFile([Message(null, "hi"), Message(null, "there")])
            .ShouldStartWith("# Bulk message delete\n\n2 messages\n\n**Unknown User** (`7`)");
}
