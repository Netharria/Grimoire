// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Logging.Settings;

/// <summary>
///     A log module's View: whether the module is on, and each log's channel. Runs with the module off too.
/// </summary>
public static class ViewLogSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Message(ModeratorCall call) =>
        Run<MessageLogConfig>(call, Module.MessageLog, MessageLogs.Title, MessageLogs.All,
            config => [ViewLogSettings.WindowLine(config.Window)]);

    public static Eff<RT, Reply> User(ModeratorCall call) =>
        Run<UserLogConfig>(call, Module.UserLog, UserLogs.Title, UserLogs.All, _ => []);

    private static Eff<RT, Reply> Run<T>(ModeratorCall call, Module module, string title, Seq<LogEntry> logs,
        Func<T, Seq<string>> extra)
        where T : class, ILogChannelDocument<T> =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, module)
        from config in Settings<RT>.Read<T>(call.Guild)
        from lines in Lines(config, logs)
        select ViewLogSettings.Render(title, enabled, logs.Zip(lines).Map(pair => (pair.First.Label, pair.Second)),
            extra(config));

    private static Eff<RT, Seq<ChannelLine>> Lines<T>(T config, Seq<LogEntry> logs)
        where T : class, ILogChannelDocument<T> =>
        logs.Traverse(log => ChannelLine<RT>.Of(config.LogChannel(log.Kind.Type))).As();
}

public static class ViewLogSettings
{
    /// <summary>The module's state first, then one line per log, then any other settings' lines.</summary>
    [Pure]
    public static Reply Render(string title, bool enabled, Seq<(string Label, ChannelLine Line)> logs,
        Seq<string> extra) =>
        Reply.Of(GrimoireColor.Purple,
            $"**Module Enabled:** {enabled}\n"
            + string.Join('\n', logs.Map(log => $"**{log.Label}:** {ChannelLine.Text(log.Line)}") + extra),
            title);

    /// <summary>The reaction removal window's line.</summary>
    [Pure]
    public static string WindowLine(QuickRemovalWindow window) =>
        $"**Reaction removal window:** {SettingsHistoryView.Duration(window.Value)}";
}
