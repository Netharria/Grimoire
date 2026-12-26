// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using D = Grimoire.Functional.Effects.Discord<Grimoire.Functional.Runtime.GrimoireRuntime>;

namespace Grimoire.UnitTests.Functional.Discord;

/// <summary>Each Discord call opens a span named for it, whether or not the call succeeds.</summary>
public sealed class DiscordSpanNamesTests
{
    private static readonly ChannelId _channel = new(20);
    private static readonly MessageId _message = new(500);
    private static readonly UserId _user = new(40);
    private static readonly RoleId _role = new(60);

    private static readonly Dictionary<string, Func<Eff<GrimoireRuntime, Unit>>> _calls = new()
    {
        ["Discord.GetGuild"] = () => D.GetGuild(Guild).Map(_ => unit),
        ["Discord.GetChannel"] = () => D.GetChannel(_channel).Map(_ => unit),
        ["Discord.GetUser"] = () => D.GetUser(_user).Map(_ => unit),
        ["Discord.GetBotMember"] = () => D.GetBotMember(Guild).Map(_ => unit),
        ["Discord.GetRole"] = () => D.GetRole(Guild, _role).Map(_ => unit),
        ["Discord.GetMessage"] = () => D.GetMessage(_channel, _message).Map(_ => unit),
        ["Discord.EditMessage"] = () =>
            D.EditMessage(_channel, _message, new DiscordMessageBuilder()),
        ["Discord.SendDirectMessage"] = () =>
            D.SendDirectMessage(_user, new DiscordMessageBuilder()),
        ["Discord.DeleteMessage"] = () => D.DeleteMessage(_channel, _message, "reason"),
        ["Discord.GetMessages"] = () => D.GetMessages(Guild, _channel, None, 10).Map(_ => unit),
        ["Discord.Ban"] = () => D.Ban(Guild, _user, None),
        ["Discord.Unban"] = () => D.Unban(Guild, _user),
        ["Discord.Kick"] = () => D.Kick(Guild, _user, None),
        ["Discord.GrantRole"] = () => D.GrantRole(Guild, _user, _role, None),
        ["Discord.RevokeRole"] = () => D.RevokeRole(Guild, _user, _role, None),
        ["Discord.PermissionsIn"] = () => D.PermissionsIn(Guild, _channel, _user).Map(_ => unit),
        ["Discord.GetOverwrites"] = () => D.GetOverwrites(Guild, _channel).Map(_ => unit),
        ["Discord.SetOverwrite"] = () =>
            D.SetEveryoneOverwrite(
                Guild,
                _channel,
                new Overwrite(DiscordPermissions.None, DiscordPermissions.None),
                "reason"
            ),
        ["Discord.CreateRole"] = () =>
            D.CreateRole(Guild, "Muted", DiscordPermissions.None, "reason").Map(_ => unit),
        ["Discord.AddReaction"] = () => D.AddReaction(Guild, _channel, _message, "🔒"),
        ["Discord.DeleteReaction"] = () =>
            D.DeleteReaction(
                Guild,
                _channel,
                _message,
                ReactionEmoji.Of(555, null, false).ShouldSucceed(),
                _user,
                "reason"
            ),
        ["Discord.GetLayout"] = () => D.GetLayout(Guild).Map(_ => unit),
        ["Discord.Existence"] = () =>
            D.Existence(Guild, new SettingTarget.Channel(_channel)).Map(_ => unit),
        ["Discord.ConfirmJoined"] = () => D.ConfirmJoined(Guild).Map(_ => unit),
        ["Discord.GetBan"] = () => D.GetBan(Guild, _user).Map(_ => unit),
        ["Discord.FindAuditLogEntry"] = () =>
            D.FindAuditLogEntry(Guild, AuditLogAction.Ban, _user).Map(_ => unit),
        ["Discord.RecentDeletes"] = () =>
            D.RecentDeletes(Guild, DeleteAuditKind.Message).Map(_ => unit),
        ["Discord.GetInvites"] = () => D.GetInvites(Guild).Map(_ => unit),
        ["Discord.ShowStatus"] = () => D.ShowStatus("you"),
    };

    public static TheoryData<string> Names => new(_calls.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_span_is_named_for_the_call(string name)
    {
        var env = new TestEnv();

        await env.Run(_calls[name]());

        env.Telemetry.Spans.Map(span => span.Operation.Name).ShouldContain(name);
    }
}
