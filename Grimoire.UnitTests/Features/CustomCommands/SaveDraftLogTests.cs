// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Functional.Capabilities;
using Grimoire.UnitTests.Functional.Fakes;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The mod-log line for a save from the editor.</summary>
public sealed class SaveDraftLogTests
{
    private static string Logged(string content, bool existed) =>
        SaveDraft
            .Saved(Call(), Command("hello", content), existed)
            .Message.Embeds.ShouldHaveSingleItem()
            .Description!;

    [Fact]
    public void A_new_name_was_learned() =>
        Logged("Hi", false)
            .ShouldBe(
                $"<@{CallFixture.Moderator}> asked <@{CallFixture.BotId}> to learn a new command: hello\n```\nHi\n```"
            );

    [Fact]
    public void An_existing_name_was_updated() =>
        Logged("Hi", true)
            .ShouldStartWith(
                $"<@{CallFixture.Moderator}> asked <@{CallFixture.BotId}> to update the command: hello\n"
            );

    [Fact]
    public void The_text_cannot_close_its_code_block() =>
        Logged("a ``` b", true).ShouldEndWith("\n```\na `\u200b`` b\n```");

    [Fact]
    public void Long_text_is_cut() =>
        Logged(new string('x', SaveDraft.LoggedTextLength + 50), true)
            .Split('\n')[2]
            .Length.ShouldBeLessThanOrEqualTo(SaveDraft.LoggedTextLength);
}
