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
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.Settings;

public partial class LogSettingsCommands
{
    public partial class Message
    {
        /// <summary><c>/Log Message View</c>: runs with the module off, and says whether it is on.</summary>
        [UsedImplicitly]
        [Command("View")]
        [Description("View the current settings for the Message Log Module.")]
        [PrivateReply]
        public Task ViewAsync(CommandContext ctx) =>
            runner.Run(
                ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                ViewLogSettings<CommandRuntime>.Message
            );
    }

    public partial class User
    {
        /// <summary><c>/Log User View</c>: runs with the module off, and says whether it is on.</summary>
        [UsedImplicitly]
        [Command("View")]
        [Description("View the current settings for the User Log module.")]
        [PrivateReply]
        public Task ViewAsync(CommandContext ctx) =>
            runner.Run(
                ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                ViewLogSettings<CommandRuntime>.User
            );
    }
}

/// <summary>
///     A log module's View: whether the module is on, and each log's channel. Runs with the module off too.
/// </summary>
public static class ViewLogSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Message(ModeratorCall call) =>
        Run<MessageLogConfig>(call, Module.MessageLog, MessageLogs.Title, MessageLogs.All, config =>
            [ViewLogSettings.WindowLine(config.Window)]
        );

    private static Eff<RT, Reply> Run<T>(
        ModeratorCall call,
        Module module,
        string title,
        Seq<LogListing> logs,
        Func<T, Seq<string>> extra
    )
        where T : class, ILogChannelDocument<T> =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, module)
        from config in Settings<RT>.Read<T>(call.Guild)
        from lines in Lines(config, logs)
        select ViewLogSettings.Render(
            title,
            enabled,
            logs.Zip(lines).Map(pair => (pair.First.Label, pair.Second)),
            extra(config)
        );

    private static Eff<RT, Seq<ChannelLine>> Lines<T>(T config, Seq<LogListing> logs)
        where T : class, ILogChannelDocument<T> =>
        logs.Traverse(log => ChannelLine<RT>.Of(config.LogChannel(log.Kind.Type))).As();

    public static Eff<RT, Reply> User(ModeratorCall call) =>
        Run<UserLogConfig>(call, Module.UserLog, UserLogs.Title, UserLogs.All, _ => []);
}

public static class ViewLogSettings
{
    /// <summary>The module's state first, then one line per log, then any other settings' lines.</summary>
    [Pure]
    public static Reply Render(
        string title,
        bool enabled,
        Seq<(string Label, ChannelLine Line)> logs,
        Seq<string> extra
    ) =>
        Reply.Of(
            GrimoireColor.Purple,
            $"**Module Enabled:** {enabled}\n"
                + string.Join(
                    '\n',
                    logs.Map(log => $"**{log.Label}:** {ChannelLine.Text(log.Line)}") + extra
                ),
            title
        );

    /// <summary>The reaction removal window's line.</summary>
    [Pure]
    public static string WindowLine(QuickRemovalWindow window) =>
        $"**Reaction removal window:** {DurationText.Of(window.Value)}";
}
