// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Telemetry;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>The guild issue tags. Pure.</summary>
public static class GuildIssueTelemetry
{
    public const string IssuePostTag = "grimoire.issue.post";
    public const string GuildIssueOutcome = "grimoire.guild_issues.outcome";

    /// <summary>The catalog's code without its id or name suffix: "log.cannot-post", "bot-missing-permissions".</summary>
    [Pure]
    public static string Code(string code) => code.Split(':', 2)[0];

    [Pure]
    public static string Label(IssuePost post) =>
        post switch
        {
            IssuePost.Posted => "posted",
            IssuePost.Held => "held",
            IssuePost.NoLog => "no_log",
            IssuePost.NotFound => "not_found",
            IssuePost.Refused => "refused",
            _ => "failed",
        };

    [Pure]
    public static Tags Post(IssuePost post) =>
        Tags.Of((GuildIssueTelemetry.IssuePostTag, Label(post)));
}
