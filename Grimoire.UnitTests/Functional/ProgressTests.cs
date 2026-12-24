// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.UnitTests.Functional;

public sealed class ProgressTests
{
    private readonly TestEnv _env = new();

    [Fact]
    public void The_first_counted_update_is_due_and_then_one_a_second()
    {
        ProgressRules.Due(None, ProgressRules.Gap).ShouldBeTrue();
        ProgressRules.Due(TimeSpan.FromMilliseconds(999), ProgressRules.Gap).ShouldBeFalse();
        ProgressRules.Due(TimeSpan.FromSeconds(1), ProgressRules.Gap).ShouldBeTrue();
    }

    [Fact]
    public async Task A_milestone_is_shown_with_the_title_and_step()
    {
        await this._env.Run(Command<CommandRuntime>.Progress("Title", "Step")).ShouldSucceed();

        var embed = this._env.Command.ProgressEdits.ShouldHaveSingleItem();
        embed.Title.ShouldBe("Title");
        embed.Description.ShouldBe("Step");
        this._env.Telemetry.Spans.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task A_counted_update_right_after_a_milestone_is_skipped_and_one_later_is_shown()
    {
        await this
            ._env.Run(
                Command<CommandRuntime>
                    .Progress("Title", "Step")
                    .Bind(_ => Command<CommandRuntime>.Progress("Title", "Checked 1 of 2", 1, 2))
            )
            .ShouldSucceed();
        this._env.Command.ProgressEdits.Count.ShouldBe(1);

        this._env.Clock.Elapsed = TimeSpan.FromSeconds(1);
        await this
            ._env.Run(Command<CommandRuntime>.Progress("Title", "Checked 1 of 2", 1, 2))
            .ShouldSucceed();
        this._env.Command.ProgressEdits.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_failed_edit_is_logged_at_debug_and_the_effect_goes_on()
    {
        this._env.Command.ProgressFails = FakeDiscord.Outage();

        await this._env.Run(Command<CommandRuntime>.Progress("Title", "Step")).ShouldSucceed();

        this._env.Log.Entries.ShouldContain(entry => entry.Level == LogLevel.Debug);
    }

    [Fact]
    public async Task A_shown_milestone_is_an_event_that_says_so()
    {
        await this
            ._env.Run(Probed(Command<CommandRuntime>.Progress("Title", "Step")))
            .ShouldSucceed();

        this.Events.ShouldBe([ProgressRules.Tags(ProgressRules.Milestone, true)]);
    }

    [Fact]
    public async Task A_failed_milestone_is_an_event_that_says_it_was_not_shown()
    {
        this._env.Command.ProgressFails = FakeDiscord.Outage();

        await this
            ._env.Run(Probed(Command<CommandRuntime>.Progress("Title", "Step")))
            .ShouldSucceed();

        this.Events.ShouldBe([ProgressRules.Tags(ProgressRules.Milestone, false)]);
    }

    [Fact]
    public async Task A_skipped_counted_update_is_an_event_that_says_it_was_not_shown()
    {
        await this
            ._env.Run(
                Probed(
                    Command<CommandRuntime>
                        .Progress("Title", "Step")
                        .Bind(_ =>
                            Command<CommandRuntime>.Progress("Title", "Checked 1 of 2", 1, 2)
                        )
                )
            )
            .ShouldSucceed();

        this.Events.ShouldBe([
            ProgressRules.Tags(ProgressRules.Milestone, true),
            ProgressRules.Tags(ProgressRules.Counted, false),
        ]);
    }

    private Seq<Tags> Events =>
        this
            ._env.Telemetry.Spans.ShouldHaveSingleItem()
            .Events.Filter(item => item.Name == TelemetryNames.ProgressEvent)
            .Map(item => item.Tags);

    private static Eff<CommandRuntime, Unit> Probed(Eff<CommandRuntime, Unit> effect) =>
        Telemetry<CommandRuntime>.Span(Operation.Event("probe", None), effect);
}

public sealed class ReplyTests
{
    [Fact]
    public void A_reply_has_no_file_until_one_is_given_and_with_file_keeps_the_rest()
    {
        var reply = Reply.Of(new DiscordEmbedBuilder().WithDescription("x").Build());

        reply.File.IsNone.ShouldBeTrue();
        var withFile = reply.WithFile("a.txt", "text");
        withFile.File.ShouldBe(Some(new ReplyFile("a.txt", "text")));
        withFile.Embed.ShouldBeSameAs(reply.Embed);
    }

    [Fact]
    public void No_pages_is_one_empty_embed_with_the_title()
    {
        var reply = Reply.Pages(DiscordColor.Gold, "Sins", []);

        reply.Embed.Author!.Name.ShouldBe("Sins");
        reply.Embed.Description.ShouldBeNullOrEmpty();
        reply.FollowUps.ShouldBeEmpty();
    }

    [Fact]
    public void A_message_without_buttons_has_no_action_row() =>
        new ReplyMessage("hi", None, []).ToBuilder().Components.ShouldBeEmpty();

    [Fact]
    public void A_message_with_buttons_has_them_in_one_row() =>
        new ReplyMessage("hi", None, [])
        {
            Buttons = [new DiscordButtonComponent(DiscordButtonStyle.Primary, "a:b:c", "Open")],
        }
            .ToBuilder()
            .Components.ShouldHaveSingleItem()
            .ShouldBeOfType<DiscordActionRowComponent>()
            .Components.Count.ShouldBe(1);
}
