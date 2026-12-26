// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.ModSettings;

internal partial class ModSettingsCommands
{
    [UsedImplicitly]
    [Command("AutoPardon")]
    [ModuleGate(Module.Moderation)]
    [Description(
        "Updates how long till sins are automatically pardoned. 0 goes back to the default."
    )]
    public Task AutoPardonAsync(
        CommandContext ctx,
        [Parameter("duration_type")]
        [Description("Select whether the duration will be in days, months or years")]
            PardonUnit durationType,
        [MinMaxValue(0, int.MaxValue)]
        [Parameter("duration_amount")]
        [Description(
            "The amount of time before sins are auto pardoned, or 0 for the default (30 years)."
        )]
            int durationAmount
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                AutoPardonRequest.Validate(
                    invocation,
                    new AutoPardonInput(call, durationType, durationAmount)
                ),
            SetAutoPardon<CommandRuntime>.Run
        );
}

public sealed record AutoPardonInput(ModeratorCallInput Call, PardonUnit Unit, int Amount);

/// <summary>The unit an auto pardon length is given in.</summary>
public enum PardonUnit
{
    [ChoiceDisplayName("Days")]
    Days,

    [ChoiceDisplayName("Months")]
    Months,

    [ChoiceDisplayName("Years")]
    Years,
}

/// <summary>An auto pardon change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record AutoPardonRequest
{
    private AutoPardonRequest(ModeratorCall call, AutoPardonChange change)
    {
        this.Call = call;
        this.Change = change;
    }

    public ModeratorCall Call { get; }
    public AutoPardonChange Change { get; }

    /// <summary>Pure and applicative: the call, and the length within the window's limits.</summary>
    [Pure]
    public static Validation<Error, AutoPardonRequest> Validate(
        Invocation invocation,
        AutoPardonInput input
    ) =>
        (ModeratorCall.Of(invocation, input.Call), AutoPardonChange.Of(input.Unit, input.Amount))
            .Apply((call, change) => new AutoPardonRequest(call, change))
            .As();
}

/// <summary>An auto pardon change: back to the default, or a window.</summary>
public closed record AutoPardonChange
{
    /// <summary>What the setting stores: none for the default.</summary>
    public AutoPardonWindow? Stored => this is To to ? to.Window : null;

    /// <summary>0 is the default; anything else is a window of that many units, within the window's limits.</summary>
    [Pure]
    public static Validation<Error, AutoPardonChange> Of(PardonUnit unit, int amount) =>
        amount == 0 ? Success<Error, AutoPardonChange>(new Reset())
        : PardonDays.Of(unit, amount) > AutoPardonWindow.MaxDays
            ? Fail<Error, AutoPardonChange>(new Invalid(AutoPardonWindow.TooLong))
        : AutoPardonWindow
            .Create(TimeSpan.FromDays(PardonDays.Of(unit, amount)))
            .Map(window => new To(window).As());

    public sealed record Reset : AutoPardonChange;

    public sealed record To(AutoPardonWindow Window) : AutoPardonChange;

    /// <summary>This case as a <see cref="AutoPardonChange" />.</summary>
    public AutoPardonChange As() => this;
}

/// <summary>A length in days: a month is 30, a year 365.</summary>
file static class PardonDays
{
    [Pure]
    public static long Of(PardonUnit unit, long amount) =>
        unit switch
        {
            PardonUnit.Days => amount,
            PardonUnit.Months => amount * 30,
            PardonUnit.Years => amount * 365,
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
        };
}

public static class SetAutoPardon<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(AutoPardonRequest request) =>
        Settings<RT>
            .Update<ModerationConfig>(request.Call, moderation =>
                Fin.Succ(moderation with { AutoPardonAfter = request.Change.Stored })
            )
            .Map(write => SetAutoPardon.Render(request, write.Match(_ => true, () => false)));
}

public static class SetAutoPardon
{
    private static string Default => AutoPardonText.Of(AutoPardonWindow.Default.Length);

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
                $"Auto pardon is already {AutoPardonText.Of(to.Window.Length)}."
            ),
            AutoPardonChange.Reset => (
                $"Auto pardon is back to its default, {Default}.",
                $"{moderator} set auto pardon back to its default, {Default}.",
                $"Auto pardon is already its default, {Default}."
            ),
        };
        return changed
            ? Reply
                .Of(GrimoireColor.Green, reply)
                .Logged(
                    GuildLogMessage.Text(
                        request.Call.Guild,
                        GuildLogType.Moderation,
                        request.Call.At,
                        log,
                        GrimoireColor.Purple
                    )
                )
            : Reply.Of(GrimoireColor.Yellow, already);
    }
}
