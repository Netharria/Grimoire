// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using LanguageExt;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     The command-name autocomplete: up to five commands the member can see, from the server's catalog. A failed
///     catalog read offers nothing.
/// </summary>
[UsedImplicitly]
internal sealed class CommandNameChoices(GrimoireEnv env) : IAutoCompleteProvider
{
    public const int Count = 5;

    public async ValueTask<IEnumerable<DiscordAutoCompleteChoice>> AutoCompleteAsync(
        AutoCompleteContext context
    )
    {
        if (context is not { Guild: { } guild, Member: { } member })
            return [];
        using var envIO = EnvIO.New();
        var catalog = await CommandCatalog<GrimoireRuntime>
            .Of(guild.GetGuildId())
            .RunAsync(new GrimoireRuntime(env), envIO);
        var viewer = new CommandViewer(
            MemberSnapshot.From(member).Roles,
            member.Permissions.HasPermission(DiscordPermission.ManageGuild)
                || member.Permissions.HasPermission(DiscordPermission.Administrator)
        );
        return catalog.Match(
            read =>
                Rank(
                        read.Commands.Values.Filter(viewer.Sees).ToSeq(),
                        context.UserInput ?? string.Empty
                    )
                    .Map(Choice),
            _ => []
        );
    }

    /// <summary>
    ///     Names that start with the typed word first, then names that contain it, then the rest by edit distance;
    ///     ties by name. The word is the input's first, lowercased. Pure.
    /// </summary>
    [Pure]
    public static Seq<LearnedCommand> Rank(Seq<LearnedCommand> commands, string input)
    {
        var word = input
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()
            ?.ToLowerInvariant()
            ?? string.Empty;
        return toSeq(
            commands
                .AsEnumerable()
                .OrderBy(command => Closeness(command.Name.Value, word))
                .ThenBy(command => command.Name.Value, StringComparer.Ordinal)
                .Take(Count)
        );
    }

    /// <summary>The choice: the name, with the placeholders it takes.</summary>
    [Pure]
    public static DiscordAutoCompleteChoice Choice(LearnedCommand command) =>
        new(
            command.Name.Value
                + (
                    command.Content.Value.Contains("%mention", StringComparison.OrdinalIgnoreCase)
                        ? " <Mention>"
                        : ""
                )
                + (
                    command.Content.Value.Contains("%message", StringComparison.OrdinalIgnoreCase)
                        ? " <Message>"
                        : ""
                ),
            command.Name.Value
        );

    private static (int Rank, int Distance) Closeness(string name, string word) =>
        word.Length == 0 ? (0, 0)
        : name.StartsWith(word, StringComparison.Ordinal) ? (0, 0)
        : name.Contains(word, StringComparison.Ordinal) ? (1, 0)
        : (2, Levenshtein(name, word));

    private static int Levenshtein(string a, string b)
    {
        var width = b.Length + 1;
        Span<int> previous = width <= StackRow ? stackalloc int[width] : new int[width];
        Span<int> current = width <= StackRow ? stackalloc int[width] : new int[width];
        for (var j = 0; j < width; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j < width; j++)
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)
                );
            var done = previous;
            previous = current;
            current = done;
        }

        return previous[b.Length];
    }

    /// <summary>The longest row of the edit distance kept on the stack.</summary>
    private const int StackRow = 128;
}
