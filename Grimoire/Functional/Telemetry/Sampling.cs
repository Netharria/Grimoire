// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     Which spans are recorded. A span with a parent follows it. A span with no parent is kept
///     only when it's one of our roots, which carry <c>grimoire.root</c>. Everything else with no parent is dropped:
///     Npgsql's spans outside a <c>Db</c> call (the migrations at startup), HttpClient spans DSharpPlus sends on its
///     own flow, and the exporters' own requests.
/// </summary>
internal sealed class GrimoireSampler : Sampler
{
    private static readonly SamplingResult _keep = new(SamplingDecision.RecordAndSample);
    private static readonly SamplingResult _drop = new(SamplingDecision.Drop);

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
        Decide(samplingParameters.ParentContext, samplingParameters.Tags) ? _keep : _drop;

    /// <summary>The rule itself. Pure.</summary>
    internal static bool Decide(
        ActivityContext parent,
        IEnumerable<KeyValuePair<string, object?>>? tags
    ) =>
        parent.TraceId != default
            ? parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded)
            : KeepRoot(tags);

    internal static bool KeepRoot(IEnumerable<KeyValuePair<string, object?>>? tags) =>
        tags?.Any(tag => tag is { Key: TelemetryNames.Root, Value: true }) ?? false;
}

/// <summary>Runs <see cref="UrlRedaction" /> over every HttpClient span before an exporter sees it.</summary>
internal sealed class RedactingProcessor : BaseProcessor<Activity>
{
    internal const string HttpSource = "System.Net.Http";
    private const string UrlFull = "url.full";

    public override void OnEnd(Activity data)
    {
        if (data.Source.Name != HttpSource || data.GetTagItem(UrlFull) is not string url)
            return;

        var redacted = UrlRedaction.Redact(url);
        if (!ReferenceEquals(redacted, url) && redacted != url)
            data.SetTag(UrlFull, redacted);
    }
}

/// <summary>
///     Replaces the interaction or webhook token in a Discord URL's path with <see cref="Placeholder" />. .NET's own
///     redaction covers query strings only. Pure.
/// </summary>
internal static partial class UrlRedaction
{
    public static string Redact(string url) =>
        TokenSegment()
            .Replace(url, match =>
                $"/{match.Groups["kind"].Value}/{match.Groups["id"].Value}/{Placeholder}"
            );

    [GeneratedRegex(
        @"/(?<kind>interactions|webhooks)/(?<id>\d+)/(?<token>[^/?#]+)",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex TokenSegment();

    public const string Placeholder = "{token}";
}
