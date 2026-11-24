// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation;
/// <summary>
///     The outbox backlog the <c>grimoire.outbox.due</c> gauge reports (spec 3.4, section 7): how many due items the
///     last tick of each outbox found, by phase. A value stuck at the tick's limit means the worker is behind.
/// </summary>
internal sealed class OutboxBacklog
{
    public const string MuteKind = "mute";
    public const string ChannelLockKind = "channel_lock";
    public const string ThreadLockKind = "thread_lock";

    private readonly Atom<HashMap<(string Kind, string Phase), int>> _due = Atom(HashMap<(string, string), int>());

    public IEnumerable<(string Kind, string Phase, int Count)> Due =>
        this._due.Value.AsIterable().Select(entry => (entry.Key.Kind, entry.Key.Phase, entry.Value));

    /// <summary>The due items the last tick of <paramref name="kind" />'s worker found, by phase (specs 3.4, 3.5).</summary>
    public void Record(string kind, int apply, int lift) =>
        this._due.Swap(due => due
            .AddOrUpdate((kind, "apply"), apply)
            .AddOrUpdate((kind, "lift"), lift));
}
