// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

/// <summary>How a saved message's history arrays are read back into rows.</summary>
public sealed class MessageHistoryReadTests
{
    private static Seq<MessageHistoryRow> Read(
        string[] kinds,
        string?[] contents,
        long[] moderators
    ) =>
        (
            Row(Stored()) with
            {
                HistoryAt = kinds
                    .Select((_, index) => Created.AddMinutes(index).UtcDateTime)
                    .ToArray(),
                HistoryKind = kinds,
                HistoryContent = contents,
                HistoryModerator = moderators,
            }
        )
            .ToStored()
            .History;

    [Fact]
    public void EachKind_ReadsAsItsCase() =>
        Read(["Created", "Edited", "DeletedByModerator"], ["a", "b", null], [0, 0, 30])
            .ShouldBe([
                new MessageHistoryRow.Created(Created, Text("a")),
                new MessageHistoryRow.Edited(Created.AddMinutes(1), Text("b")),
                new MessageHistoryRow.DeletedByModerator(
                    Created.AddMinutes(2),
                    new ModeratorId(30)
                ),
            ]);

    [Fact]
    public void ATextRowWithoutText_IsLeftOut() =>
        Read(["Created", "Edited"], ["a", null], [0, 0])
            .ShouldBe([new MessageHistoryRow.Created(Created, Text("a"))]);

    [Fact]
    public void AModeratorDeleteWithoutAModerator_IsADelete() =>
        Read(["DeletedByModerator"], [null], [0])
            .ShouldBe([new MessageHistoryRow.Deleted(Created)]);
}
