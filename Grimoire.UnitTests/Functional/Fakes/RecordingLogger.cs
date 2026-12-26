// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>An <see cref="ILogger{T}" /> that keeps each entry, for classes that log through one directly.</summary>
public sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly Atom<Seq<(LogLevel Level, string Message, Exception? Exception)>> _entries =
        Atom(Seq<(LogLevel, string, Exception?)>());

    public Seq<(LogLevel Level, string Message, Exception? Exception)> Entries =>
        this._entries.Value;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) =>
        this._entries.Swap(entries =>
            entries.Add((logLevel, formatter(state, exception), exception))
        );
}
