// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.ModSettings;

public sealed record AutoPardonInput(ModeratorCallInput Call, Duration Unit, int Amount);

/// <summary>An auto pardon change: back to the default, or a window.</summary>
public abstract record AutoPardonChange
{
    private AutoPardonChange()
    {
    }

    /// <summary>What the setting stores: none for the default.</summary>
    public TimeSpan? Stored => this is To to ? to.Window.Length : null;

    /// <summary>0 is the default; anything else is a window of that many units, within the window's limits.</summary>
    [Pure]
    public static Validation<Error, AutoPardonChange> Of(Duration unit, int amount) =>
        amount == 0 ? Success<Error, AutoPardonChange>(new Reset())
        : unit.GetDays(amount) > AutoPardonWindow.MaxDays ? Fail<Error, AutoPardonChange>(
            new Invalid(AutoPardonWindow.TooLong))
        : AutoPardonWindow.Create(unit.GetTimeSpan(amount)).Map(AutoPardonChange (window) => new To(window));

    public sealed record Reset : AutoPardonChange;

    public sealed record To(AutoPardonWindow Window) : AutoPardonChange;
}

/// <summary>An auto pardon change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record AutoPardonRequest
{
    private AutoPardonRequest(ModeratorCall call, AutoPardonChange change)
    {
        Call = call;
        Change = change;
    }

    public ModeratorCall Call { get; }
    public AutoPardonChange Change { get; }

    /// <summary>Pure and applicative: the call, and the length within the window's limits.</summary>
    [Pure]
    public static Validation<Error, AutoPardonRequest> Validate(Invocation invocation, AutoPardonInput input) =>
        (ModeratorCall.Of(invocation, input.Call), AutoPardonChange.Of(input.Unit, input.Amount))
        .Apply((call, change) => new AutoPardonRequest(call, change))
        .As();
}

public static class SetAutoPardon<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(AutoPardonRequest request) =>
        Settings<RT>.Update<ModerationConfig>(request.Call,
                moderation => Fin.Succ(moderation with { AutoPardonAfter = request.Change.Stored }))
            .Map(write => SetAutoPardon.Render(request, write.Match(_ => true, () => false)));
}

public static class SetAutoPardon
{
    /// <summary>Green and logged when the window changed; yellow, saying it's already so, when it didn't.</summary>
    [Pure]
    public static Reply Render(AutoPardonRequest request, bool changed)
    {
        var moderator = MentionText.Of(request.Call.Acting.Moderator);
        var (reply, log, already) = request.Change switch
        {
            AutoPardonChange.To to => (
                $"Sins are now pardoned automatically after {AutoPardonText.Of(to.Window.Length)}.",
                $"{moderator} set auto pardon to {AutoPardonText.Of(to.Window.Length)}.",
                $"Auto pardon is already {AutoPardonText.Of(to.Window.Length)}."),
            _ => (
                $"Auto pardon is back to its default, {Default}.",
                $"{moderator} set auto pardon back to its default, {Default}.",
                $"Auto pardon is already its default, {Default}.")
        };
        return changed
            ? Reply.Of(GrimoireColor.Green, reply).Logged(GuildLogMessage.Text(request.Call.Guild,
                GuildLogType.Moderation, request.Call.At, log, GrimoireColor.Purple))
            : Reply.Of(GrimoireColor.Yellow, already);
    }

    private static string Default => AutoPardonText.Of(AutoPardonWindow.Default.Length);
}
