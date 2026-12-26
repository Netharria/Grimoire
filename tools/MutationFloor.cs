// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json.Nodes;

if (args.Length is 0 or > 2)
{
    Console.Error.WriteLine(
        "Usage: dotnet run tools/MutationFloor.cs -- <mutation-report.json> [floor]"
    );
    return 2;
}

var report = JsonNode.Parse(File.ReadAllText(args[0]))!;
var floor = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 60;
var root = Directory.GetCurrentDirectory() + Path.DirectorySeparatorChar;
var scores = report["files"]!
    .AsObject()
    .Select(file =>
        FileScore.Of(file.Key.Replace(root, string.Empty, StringComparison.Ordinal), file.Value!)
    )
    .Where(score => score.Valid > 0)
    .ToList();
var below = scores
    .Where(score => score.Percent < floor && !Exceptions.Paths.Contains(score.Path))
    .OrderBy(score => score.Percent)
    .ToList();

foreach (var score in below)
    Console.WriteLine(score.Line);
foreach (
    var score in scores.Where(score =>
        score.Percent < floor && Exceptions.Paths.Contains(score.Path)
    )
)
    Console.WriteLine($"{score.Line}  (excepted)");
Console.WriteLine(
    string.Create(
        CultureInfo.InvariantCulture,
        $"{below.Count} of {scores.Count} mutated files are under {floor}%."
    )
);
return below.Count == 0 ? 0 : 1;

/// <summary>One file's mutants, counted as Stryker scores them.</summary>
/// <summary>The files allowed under the floor: each one's surviving mutants are equivalent.</summary>
internal static class Exceptions
{
    public static readonly string[] Paths = ["Grimoire/Features/Moderation/OutboxSteps.cs"];
}

internal sealed record FileScore(string Path, int Killed, int Survived, int NoCoverage)
{
    /// <summary>The mutants that count toward the score.</summary>
    public int Valid => this.Killed + this.Survived + this.NoCoverage;

    /// <summary>Killed and timed-out mutants over the valid ones, as a percentage.</summary>
    public double Percent => this.Valid == 0 ? 100 : 100.0 * this.Killed / this.Valid;

    /// <summary>The file's report line: score, counts and path.</summary>
    public string Line =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{this.Percent, 5:0.0}%  killed {this.Killed, 4}  survived {this.Survived, 4}  "
                + $"no coverage {this.NoCoverage, 4}  {this.Path}"
        );

    /// <summary>The score of a file entry in a Stryker JSON report.</summary>
    public static FileScore Of(string path, JsonNode file)
    {
        var statuses = file["mutants"]!
            .AsArray()
            .Select(mutant => mutant!["status"]!.GetValue<string>())
            .ToList();
        return new FileScore(
            path,
            statuses.Count(status => status is "Killed" or "Timeout"),
            statuses.Count(status => status is "Survived"),
            statuses.Count(status => status is "NoCoverage")
        );
    }
}
