// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;

namespace Grimoire.UnitTests.Domain;

/// <summary>
///     Mutes and locks move only forward, Pending → Active, and Pending or Active → Expired or Removed. The tables'
///     check constraints hold the same rules.
/// </summary>
public sealed class ItemStateTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly ModeratorId _moderator = new(5);

    public static TheoryData<string> AllStates =>
        [
            nameof(ItemState.Pending),
            nameof(ItemState.Active),
            nameof(ItemState.Expired),
            nameof(ItemState.Removed),
        ];

    private static ItemState Pending => new ItemState.Pending();
    private static ItemState Active => new ItemState.Active(_at.AddMinutes(-10));
    private static ItemState Expired => new ItemState.Expired(_at.AddMinutes(-5));
    private static ItemState Removed => new ItemState.Removed(_at.AddMinutes(-5), _moderator, None);

    [Fact]
    public void OnlyPending_CanBeActivated()
    {
        Pending.Activate(_at).ShouldSucceed().ShouldBe(new ItemState.Active(_at));
        Active.Activate(_at).ShouldFail().ShouldBeOfType<Invalid>();
        Expired.Activate(_at).ShouldFail().ShouldBeOfType<Invalid>();
        Removed.Activate(_at).ShouldFail().ShouldBeOfType<Invalid>();
    }

    [Theory]
    [MemberData(nameof(AllStates))]
    public void OnlyAnItemInForce_CanExpireOrBeRemoved(string name)
    {
        var state = StateNamed(name);

        if (state.InForce)
        {
            state.Expire(_at).ShouldSucceed().ShouldBe(new ItemState.Expired(_at));
            state
                .Remove(_moderator, None, _at)
                .ShouldSucceed()
                .ShouldBe(new ItemState.Removed(_at, _moderator, None));
        }
        else
        {
            state
                .Expire(_at)
                .ShouldFail()
                .ShouldBeOfType<Invalid>()
                .Message.ShouldBe($"An item that is {name} can't be expired.");
            state.Remove(_moderator, None, _at).ShouldFail().ShouldBeOfType<Invalid>();
        }
    }

    [Fact]
    public void ARefusal_SaysWhatCannotHappen()
    {
        Active
            .Activate(_at)
            .ShouldFail()
            .Message.ShouldBe("An item that is Active can't be activated.");
        Expired
            .Remove(_moderator, None, _at)
            .ShouldFail()
            .Message.ShouldBe("An item that is Expired can't be removed.");
    }

    [Theory]
    [MemberData(nameof(AllStates))]
    public void InForce_IsPendingOrActive(string name) =>
        StateNamed(name)
            .InForce.ShouldBe(name is nameof(ItemState.Pending) or nameof(ItemState.Active));

    [Theory]
    [MemberData(nameof(AllStates))]
    public void TheStoredName_IsTheStatesName(string name) =>
        ItemRecords.StateName(StateNamed(name)).ShouldBe(name);

    [Fact]
    public void A_stored_row_with_an_unknown_state_names_its_table_and_state() =>
        Should
            .Throw<InvariantViolationException>(() =>
                ItemRecords.State("Paused", null, null, None, null, "Mutes")
            )
            .Message.ShouldBe("A stored row of Mutes has an unknown state, Paused.");

    [Fact]
    public void A_stored_row_missing_a_field_its_state_requires_names_its_table() =>
        Should
            .Throw<InvariantViolationException>(() =>
                ItemRecords.State(nameof(ItemState.Active), null, null, None, null, "Locks")
            )
            .Message.ShouldBe("A stored row of Locks is missing a field its state requires.");

    private static ItemState StateNamed(string name) =>
        name switch
        {
            nameof(ItemState.Pending) => Pending,
            nameof(ItemState.Active) => Active,
            nameof(ItemState.Expired) => Expired,
            _ => Removed,
        };
}
