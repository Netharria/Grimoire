// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

public sealed class MessageStateTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly ModeratorId _moderator = new(30);

    private static MessageContent Text(string text) => MessageContent.Create(text).ShouldSucceed();

    private static MessageHistoryRow Row(int minutes, MessageHistoryKind kind, string? text = null,
        ModeratorId? moderator = null) =>
        new(_at.AddMinutes(minutes), kind, Optional(text).Map(Text), Optional(moderator));

    [Fact]
    public void NoRows_IsLiveWithoutText() =>
        MessageState.Of([]).ShouldBe(new MessageState.Live(None));

    [Fact]
    public void CreatedOnly_IsLiveWithItsText() =>
        MessageState.Of([Row(0, MessageHistoryKind.Created, "hi")]).ShouldBe(new MessageState.Live(Text("hi")));

    [Fact]
    public void TheNewestEdit_Wins_InAnyOrder() =>
        MessageState.Of([
            Row(5, MessageHistoryKind.Edited, "third"), Row(0, MessageHistoryKind.Created, "first"),
            Row(2, MessageHistoryKind.Edited, "second")
        ]).ShouldBe(new MessageState.Live(Text("third")));

    [Fact]
    public void ADelete_IsFinal_EvenBeforeALaterStampedEdit() =>
        MessageState.Of([
            Row(0, MessageHistoryKind.Created, "hi"), Row(1, MessageHistoryKind.Deleted),
            Row(2, MessageHistoryKind.Edited, "late")
        ]).ShouldBe(new MessageState.Deleted(_at.AddMinutes(1), None));

    [Fact]
    public void ADeleteByAModerator_CarriesTheModerator() =>
        MessageState.Of([
            Row(0, MessageHistoryKind.Created, "hi"), Row(1, MessageHistoryKind.DeletedByModerator, moderator: _moderator)
        ]).ShouldBe(new MessageState.Deleted(_at.AddMinutes(1), _moderator));

    [Fact]
    public void Versions_AreTheTexts_OldestFirst_WithoutDeletes() =>
        MessageState.Versions([
            Row(3, MessageHistoryKind.Deleted), Row(2, MessageHistoryKind.Edited, "b"),
            Row(0, MessageHistoryKind.Created, "a")
        ]).ShouldBe([(_at, Text("a")), (_at.AddMinutes(2), Text("b"))]);
}
