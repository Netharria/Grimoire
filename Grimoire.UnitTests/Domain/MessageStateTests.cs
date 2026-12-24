// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

public sealed class MessageStateTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly ModeratorId _moderator = new(30);

    private static MessageContent Text(string text) => MessageContent.Create(text).ShouldSucceed();

    private static MessageHistoryRow Created(int minutes, string text) =>
        new MessageHistoryRow.Created(_at.AddMinutes(minutes), Text(text));

    private static MessageHistoryRow Edited(int minutes, string text) =>
        new MessageHistoryRow.Edited(_at.AddMinutes(minutes), Text(text));

    private static MessageHistoryRow Deleted(int minutes) =>
        new MessageHistoryRow.Deleted(_at.AddMinutes(minutes));

    [Fact]
    public void NoRows_IsLiveWithoutText() =>
        MessageState.Of([]).ShouldBe(new MessageState.Live(None));

    [Fact]
    public void CreatedOnly_IsLiveWithItsText() =>
        MessageState.Of([Created(0, "hi")]).ShouldBe(new MessageState.Live(Text("hi")));

    [Fact]
    public void TheNewestEdit_Wins_InAnyOrder() =>
        MessageState
            .Of([Edited(5, "third"), Created(0, "first"), Edited(2, "second")])
            .ShouldBe(new MessageState.Live(Text("third")));

    [Fact]
    public void ADelete_IsFinal_EvenBeforeALaterStampedEdit() =>
        MessageState
            .Of([Created(0, "hi"), Deleted(1), Edited(2, "late")])
            .ShouldBe(new MessageState.Deleted(_at.AddMinutes(1), None));

    [Fact]
    public void ADeleteByAModerator_CarriesTheModerator() =>
        MessageState
            .Of([
                Created(0, "hi"),
                new MessageHistoryRow.DeletedByModerator(_at.AddMinutes(1), _moderator),
            ])
            .ShouldBe(new MessageState.Deleted(_at.AddMinutes(1), _moderator));

    [Fact]
    public void Versions_AreTheTexts_OldestFirst_WithoutDeletes() =>
        MessageState
            .Versions([Deleted(3), Edited(2, "b"), Created(0, "a")])
            .ShouldBe([(_at, Text("a")), (_at.AddMinutes(2), Text("b"))]);
}
