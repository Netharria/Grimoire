// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Logging;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Functional.Runtime;

/// <summary>
///     The runtime for event handlers and background workers. Each <c>Has</c> tells language-ext where to find a
///     capability: <c>Clock&lt;RT&gt;</c> and the other modules work with any runtime that has it.
/// </summary>
public sealed record GrimoireRuntime(GrimoireEnv Env)
    : Has<Eff<GrimoireRuntime>, ITimeIO>,
        Has<Eff<GrimoireRuntime>, ILogIO>,
        Has<Eff<GrimoireRuntime>, IAlertIO>,
        Has<Eff<GrimoireRuntime>, IGuildLogIO>,
        Has<Eff<GrimoireRuntime>, ITelemetryIO>,
        Has<Eff<GrimoireRuntime>, IDatabaseIO>,
        Has<Eff<GrimoireRuntime>, IDiscordIO>,
        Has<Eff<GrimoireRuntime>, IGuildIssueIO>,
        Has<Eff<GrimoireRuntime>, IPluralKitIO>,
        Has<Eff<GrimoireRuntime>, ISettingsIO>,
        Has<Eff<GrimoireRuntime>, IBanHandoffIO>,
        Has<Eff<GrimoireRuntime>, IThreadLockIO>,
        Has<Eff<GrimoireRuntime>, IBotDeletionIO>,
        Has<Eff<GrimoireRuntime>, ISpamTrackerIO>,
        Has<Eff<GrimoireRuntime>, IDeleteClaimIO>,
        Has<Eff<GrimoireRuntime>, IAttachmentIO>,
        Has<Eff<GrimoireRuntime>, IKnownProfilesIO>,
        Has<Eff<GrimoireRuntime>, IInviteTrackerIO>,
        Has<Eff<GrimoireRuntime>, IXpCooldownIO>,
        Has<Eff<GrimoireRuntime>, ICommandCatalogIO>,
        Has<Eff<GrimoireRuntime>, ICommandDraftsIO>,
        Has<Eff<GrimoireRuntime>, IWarningsIO>,
        Has<Eff<GrimoireRuntime>, IIssueThrottleIO>,
        Has<Eff<GrimoireRuntime>, IGatewayHealthIO>
{
    static K<Eff<GrimoireRuntime>, IAlertIO> Has<Eff<GrimoireRuntime>, IAlertIO>.Ask =>
        Get(rt => rt.Env.Alerts);

    static K<Eff<GrimoireRuntime>, IAttachmentIO> Has<Eff<GrimoireRuntime>, IAttachmentIO>.Ask =>
        Get(rt => rt.Env.Attachments);

    static K<Eff<GrimoireRuntime>, IBanHandoffIO> Has<Eff<GrimoireRuntime>, IBanHandoffIO>.Ask =>
        Get(rt => rt.Env.BanHandoff);

    static K<Eff<GrimoireRuntime>, IBotDeletionIO> Has<Eff<GrimoireRuntime>, IBotDeletionIO>.Ask =>
        Get(rt => rt.Env.BotDeletions);

    static K<Eff<GrimoireRuntime>, ICommandCatalogIO> Has<
        Eff<GrimoireRuntime>,
        ICommandCatalogIO
    >.Ask => Get(rt => rt.Env.CommandCatalog);

    static K<Eff<GrimoireRuntime>, ICommandDraftsIO> Has<
        Eff<GrimoireRuntime>,
        ICommandDraftsIO
    >.Ask => Get(rt => rt.Env.CommandDrafts);

    static K<Eff<GrimoireRuntime>, IDatabaseIO> Has<Eff<GrimoireRuntime>, IDatabaseIO>.Ask =>
        Get(rt => rt.Env.Database);

    static K<Eff<GrimoireRuntime>, IDeleteClaimIO> Has<Eff<GrimoireRuntime>, IDeleteClaimIO>.Ask =>
        Get(rt => rt.Env.DeleteClaims);

    static K<Eff<GrimoireRuntime>, IDiscordIO> Has<Eff<GrimoireRuntime>, IDiscordIO>.Ask =>
        Get(rt => rt.Env.Discord);

    static K<Eff<GrimoireRuntime>, IGatewayHealthIO> Has<
        Eff<GrimoireRuntime>,
        IGatewayHealthIO
    >.Ask => Get(rt => rt.Env.GatewayHealth);

    static K<Eff<GrimoireRuntime>, IGuildIssueIO> Has<Eff<GrimoireRuntime>, IGuildIssueIO>.Ask =>
        Get(rt => rt.Env.GuildIssues);

    static K<Eff<GrimoireRuntime>, IGuildLogIO> Has<Eff<GrimoireRuntime>, IGuildLogIO>.Ask =>
        Get(rt => rt.Env.GuildLog);

    static K<Eff<GrimoireRuntime>, IInviteTrackerIO> Has<
        Eff<GrimoireRuntime>,
        IInviteTrackerIO
    >.Ask => Get(rt => rt.Env.Invites);

    static K<Eff<GrimoireRuntime>, IIssueThrottleIO> Has<
        Eff<GrimoireRuntime>,
        IIssueThrottleIO
    >.Ask => Get(rt => rt.Env.IssueThrottle);

    static K<Eff<GrimoireRuntime>, IKnownProfilesIO> Has<
        Eff<GrimoireRuntime>,
        IKnownProfilesIO
    >.Ask => Get(rt => rt.Env.KnownProfiles);

    static K<Eff<GrimoireRuntime>, ILogIO> Has<Eff<GrimoireRuntime>, ILogIO>.Ask =>
        Get(rt => rt.Env.Log);

    static K<Eff<GrimoireRuntime>, IPluralKitIO> Has<Eff<GrimoireRuntime>, IPluralKitIO>.Ask =>
        Get(rt => rt.Env.PluralKit);

    static K<Eff<GrimoireRuntime>, ISettingsIO> Has<Eff<GrimoireRuntime>, ISettingsIO>.Ask =>
        Get(rt => rt.Env.Settings);

    static K<Eff<GrimoireRuntime>, ISpamTrackerIO> Has<Eff<GrimoireRuntime>, ISpamTrackerIO>.Ask =>
        Get(rt => rt.Env.SpamTracker);

    static K<Eff<GrimoireRuntime>, ITelemetryIO> Has<Eff<GrimoireRuntime>, ITelemetryIO>.Ask =>
        Get(rt => rt.Env.Telemetry);

    static K<Eff<GrimoireRuntime>, IThreadLockIO> Has<Eff<GrimoireRuntime>, IThreadLockIO>.Ask =>
        Get(rt => rt.Env.ThreadLocks);

    static K<Eff<GrimoireRuntime>, ITimeIO> Has<Eff<GrimoireRuntime>, ITimeIO>.Ask =>
        Get(rt => rt.Env.Time);

    static K<Eff<GrimoireRuntime>, IWarningsIO> Has<Eff<GrimoireRuntime>, IWarningsIO>.Ask =>
        Get(rt => rt.Env.Warnings);

    static K<Eff<GrimoireRuntime>, IXpCooldownIO> Has<Eff<GrimoireRuntime>, IXpCooldownIO>.Ask =>
        Get(rt => rt.Env.XpCooldowns);

    private static Eff<GrimoireRuntime, A> Get<A>(Func<GrimoireRuntime, A> select) =>
        Eff<GrimoireRuntime, A>.Lift(select);
}

/// <summary>
///     The capabilities every runtime shares. Production builds it once from DI; a unit test builds one from fakes.
///     Each capability is a field here and a <c>Has</c> on each runtime.
/// </summary>
public sealed record GrimoireEnv(
    ITimeIO Time,
    ILogIO Log,
    IAlertIO Alerts,
    IGuildLogIO GuildLog,
    ITelemetryIO Telemetry,
    IDatabaseIO Database,
    IDiscordIO Discord,
    IGuildIssueIO GuildIssues,
    IPluralKitIO PluralKit,
    ISettingsIO Settings,
    IBanHandoffIO BanHandoff,
    IThreadLockIO ThreadLocks,
    IBotDeletionIO BotDeletions,
    ISpamTrackerIO SpamTracker,
    IDeleteClaimIO DeleteClaims,
    IAttachmentIO Attachments,
    IKnownProfilesIO KnownProfiles,
    IInviteTrackerIO Invites,
    IXpCooldownIO XpCooldowns,
    ICommandCatalogIO CommandCatalog,
    ICommandDraftsIO CommandDrafts,
    IWarningsIO Warnings,
    IIssueThrottleIO IssueThrottle,
    IGatewayHealthIO GatewayHealth
);

/// <summary>
///     The runtime for one command invocation: everything in <see cref="GrimoireRuntime" /> plus the reply capability.
///     It's built per invocation: the reply belongs to that interaction.
/// </summary>
public sealed record CommandRuntime(GrimoireEnv Env, ICommandIO Command)
    : Has<Eff<CommandRuntime>, ITimeIO>,
        Has<Eff<CommandRuntime>, ILogIO>,
        Has<Eff<CommandRuntime>, IAlertIO>,
        Has<Eff<CommandRuntime>, IGuildLogIO>,
        Has<Eff<CommandRuntime>, ITelemetryIO>,
        Has<Eff<CommandRuntime>, IDatabaseIO>,
        Has<Eff<CommandRuntime>, IDiscordIO>,
        Has<Eff<CommandRuntime>, IGuildIssueIO>,
        Has<Eff<CommandRuntime>, IPluralKitIO>,
        Has<Eff<CommandRuntime>, ISettingsIO>,
        Has<Eff<CommandRuntime>, IBanHandoffIO>,
        Has<Eff<CommandRuntime>, IThreadLockIO>,
        Has<Eff<CommandRuntime>, IBotDeletionIO>,
        Has<Eff<CommandRuntime>, ISpamTrackerIO>,
        Has<Eff<CommandRuntime>, IDeleteClaimIO>,
        Has<Eff<CommandRuntime>, IAttachmentIO>,
        Has<Eff<CommandRuntime>, IKnownProfilesIO>,
        Has<Eff<CommandRuntime>, IInviteTrackerIO>,
        Has<Eff<CommandRuntime>, IXpCooldownIO>,
        Has<Eff<CommandRuntime>, ICommandCatalogIO>,
        Has<Eff<CommandRuntime>, ICommandDraftsIO>,
        Has<Eff<CommandRuntime>, IWarningsIO>,
        Has<Eff<CommandRuntime>, IIssueThrottleIO>,
        Has<Eff<CommandRuntime>, IGatewayHealthIO>,
        Has<Eff<CommandRuntime>, ICommandIO>
{
    static K<Eff<CommandRuntime>, IAlertIO> Has<Eff<CommandRuntime>, IAlertIO>.Ask =>
        Get(rt => rt.Env.Alerts);

    static K<Eff<CommandRuntime>, IAttachmentIO> Has<Eff<CommandRuntime>, IAttachmentIO>.Ask =>
        Get(rt => rt.Env.Attachments);

    static K<Eff<CommandRuntime>, IBanHandoffIO> Has<Eff<CommandRuntime>, IBanHandoffIO>.Ask =>
        Get(rt => rt.Env.BanHandoff);

    static K<Eff<CommandRuntime>, IBotDeletionIO> Has<Eff<CommandRuntime>, IBotDeletionIO>.Ask =>
        Get(rt => rt.Env.BotDeletions);

    static K<Eff<CommandRuntime>, ICommandCatalogIO> Has<
        Eff<CommandRuntime>,
        ICommandCatalogIO
    >.Ask => Get(rt => rt.Env.CommandCatalog);

    static K<Eff<CommandRuntime>, ICommandDraftsIO> Has<
        Eff<CommandRuntime>,
        ICommandDraftsIO
    >.Ask => Get(rt => rt.Env.CommandDrafts);

    static K<Eff<CommandRuntime>, ICommandIO> Has<Eff<CommandRuntime>, ICommandIO>.Ask =>
        Get(rt => rt.Command);
    static K<Eff<CommandRuntime>, IDatabaseIO> Has<Eff<CommandRuntime>, IDatabaseIO>.Ask =>
        Get(rt => rt.Env.Database);

    static K<Eff<CommandRuntime>, IDeleteClaimIO> Has<Eff<CommandRuntime>, IDeleteClaimIO>.Ask =>
        Get(rt => rt.Env.DeleteClaims);

    static K<Eff<CommandRuntime>, IDiscordIO> Has<Eff<CommandRuntime>, IDiscordIO>.Ask =>
        Get(rt => rt.Env.Discord);

    static K<Eff<CommandRuntime>, IGatewayHealthIO> Has<
        Eff<CommandRuntime>,
        IGatewayHealthIO
    >.Ask => Get(rt => rt.Env.GatewayHealth);

    static K<Eff<CommandRuntime>, IGuildIssueIO> Has<Eff<CommandRuntime>, IGuildIssueIO>.Ask =>
        Get(rt => rt.Env.GuildIssues);

    static K<Eff<CommandRuntime>, IGuildLogIO> Has<Eff<CommandRuntime>, IGuildLogIO>.Ask =>
        Get(rt => rt.Env.GuildLog);

    static K<Eff<CommandRuntime>, IInviteTrackerIO> Has<
        Eff<CommandRuntime>,
        IInviteTrackerIO
    >.Ask => Get(rt => rt.Env.Invites);

    static K<Eff<CommandRuntime>, IIssueThrottleIO> Has<
        Eff<CommandRuntime>,
        IIssueThrottleIO
    >.Ask => Get(rt => rt.Env.IssueThrottle);

    static K<Eff<CommandRuntime>, IKnownProfilesIO> Has<
        Eff<CommandRuntime>,
        IKnownProfilesIO
    >.Ask => Get(rt => rt.Env.KnownProfiles);

    static K<Eff<CommandRuntime>, ILogIO> Has<Eff<CommandRuntime>, ILogIO>.Ask =>
        Get(rt => rt.Env.Log);

    static K<Eff<CommandRuntime>, IPluralKitIO> Has<Eff<CommandRuntime>, IPluralKitIO>.Ask =>
        Get(rt => rt.Env.PluralKit);

    static K<Eff<CommandRuntime>, ISettingsIO> Has<Eff<CommandRuntime>, ISettingsIO>.Ask =>
        Get(rt => rt.Env.Settings);

    static K<Eff<CommandRuntime>, ISpamTrackerIO> Has<Eff<CommandRuntime>, ISpamTrackerIO>.Ask =>
        Get(rt => rt.Env.SpamTracker);

    static K<Eff<CommandRuntime>, ITelemetryIO> Has<Eff<CommandRuntime>, ITelemetryIO>.Ask =>
        Get(rt => rt.Env.Telemetry);

    static K<Eff<CommandRuntime>, IThreadLockIO> Has<Eff<CommandRuntime>, IThreadLockIO>.Ask =>
        Get(rt => rt.Env.ThreadLocks);

    static K<Eff<CommandRuntime>, ITimeIO> Has<Eff<CommandRuntime>, ITimeIO>.Ask =>
        Get(rt => rt.Env.Time);

    static K<Eff<CommandRuntime>, IWarningsIO> Has<Eff<CommandRuntime>, IWarningsIO>.Ask =>
        Get(rt => rt.Env.Warnings);

    static K<Eff<CommandRuntime>, IXpCooldownIO> Has<Eff<CommandRuntime>, IXpCooldownIO>.Ask =>
        Get(rt => rt.Env.XpCooldowns);

    private static Eff<CommandRuntime, A> Get<A>(Func<CommandRuntime, A> select) =>
        Eff<CommandRuntime, A>.Lift(select);
}
