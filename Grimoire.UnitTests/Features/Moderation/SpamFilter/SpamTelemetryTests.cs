// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Moderation.SpamFilter;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Mute.MuteFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary>The spam filter's bounded tag values.</summary>
public sealed class SpamTelemetryTests
{
    private static MuteNotice Notice =>
        new(
            Guild,
            GuildName,
            Target,
            SinNumber,
            new ModerationActor.System(),
            SpamEscalation.Length(0),
            None,
            At
        );

    public static TheoryData<string, string> Outcomes =>
        new()
        {
            { "applied", "muted" },
            { "queued", "queued" },
            { "already", "already_muted" },
            { nameof(NotMutedBecause.ModerationOff), "moderation_off" },
            { nameof(NotMutedBecause.NoMuteRole), "no_mute_role" },
            { nameof(NotMutedBecause.MuteRoleMissing), "mute_role_missing" },
            { nameof(NotMutedBecause.CannotGiveRole), "cannot_give_role" },
        };

    [Fact]
    public void TheVerdict_IsSpamOrClean()
    {
        SpamTelemetry.Of(new SpamVerdict.Spam(70)).ShouldBe("spam");
        SpamTelemetry.Of(new SpamVerdict.Clean()).ShouldBe("clean");
    }

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void EachOutcome_HasItsTag(string outcome, string tag)
    {
        SpamOutcome value = outcome switch
        {
            "applied" => new SpamOutcome.Muted(
                Notice,
                new DirectMessageOutcome.Sent(),
                new MuteApplication.Applied(At)
            ),
            "queued" => new SpamOutcome.Muted(
                Notice,
                new DirectMessageOutcome.Sent(),
                MuteApplication.Queued.Of(new Unavailable("down"))
            ),
            "already" => new SpamOutcome.AlreadyMuted(
                AMute(new ItemState.Pending(), At.AddHours(1))
            ),
            _ => new SpamOutcome.NotMuted(Enum.Parse<NotMutedBecause>(outcome)),
        };

        SpamTelemetry.Of(value).ShouldBe(tag);
    }
}

/// <summary>The spam filter's wording.</summary>
public sealed class SpamEmbedsTests
{
    [Fact]
    public void TheDm_IsFromMuted() =>
        CatchSpam
            .DirectMessage(
                new MuteNotice(
                    Guild,
                    GuildName,
                    Target,
                    SinNumber,
                    new ModerationActor.System(),
                    SpamEscalation.Length(1),
                    None,
                    At
                )
            )
            .Author!.Name.ShouldBe("Muted");

    [Theory]
    [InlineData(NotMutedBecause.ModerationOff, "the Moderation module is off.")]
    [InlineData(
        NotMutedBecause.NoMuteRole,
        "no mute role is set. Use `/Mutes Create` or `/Mutes Set`."
    )]
    [InlineData(NotMutedBecause.MuteRoleMissing, "the mute role no longer exists.")]
    [InlineData(NotMutedBecause.CannotGiveRole, "I can't give the mute role.")]
    public void EachReason_IsWorded(NotMutedBecause why, string ending) =>
        CatchSpam
            .NotMuted(Target, new ChannelId(20), why)
            .ShouldBe($"Deleted spam from <@{Target.Value}> in <#20>. Nobody was muted: {ending}");
}
