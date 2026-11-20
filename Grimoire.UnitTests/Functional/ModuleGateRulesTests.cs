// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Reflection;
using DSharpPlus.Commands;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared.Attributes;
using Grimoire.Functional.Boundary;
using Module = Grimoire.Settings.Enums.Module;

namespace Grimoire.UnitTests.Functional;

/// <summary>The rules for the two module gates (spec 3.1, section 3.9).</summary>
public sealed class ModuleGateRulesTests
{
    private static readonly Type[] _types = typeof(CommandRunner).Assembly.GetTypes();

    private static IEnumerable<MethodInfo> CommandMethods => _types
        .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
                                            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        .Where(method => method.GetCustomAttribute<CommandAttribute>() is not null);

    /// <summary>The method, then each class it is declared in, inner to outer: where a gate can sit.</summary>
    private static IEnumerable<MemberInfo> Scopes(MethodInfo method)
    {
        yield return method;
        for (var type = method.DeclaringType; type is not null; type = type.DeclaringType)
            yield return type;
    }

    // IsDefined, not GetCustomAttribute: DSharpPlus's RequirePermissions derives from RequireGuild, so /Warn carries
    // two RequireGuild attributes, which GetCustomAttribute refuses as ambiguous.
    private static bool Has<TAttribute>(MethodInfo method) where TAttribute : Attribute
        => Scopes(method).Any(scope => scope.IsDefined(typeof(TAttribute)));

    [Fact]
    public void NoCommand_HasBothGates()
        => CommandMethods
            .Where(method => Has<ModuleGateAttribute>(method) && Has<RequireModuleEnabledAttribute>(method))
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .ShouldBeEmpty();

    [Fact]
    public void EveryGatedCommand_IsGuildOnly()
        => CommandMethods
            .Where(Has<ModuleGateAttribute>)
            .Where(method => !Has<RequireGuildAttribute>(method))
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .ShouldBeEmpty();

    [Fact]
    public void NothingIsGatedOnGeneral()
        => _types.SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
                                                     | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Cast<MemberInfo>().Prepend(type))
            .Select(member => member.GetCustomAttribute<ModuleGateAttribute>())
            .OfType<ModuleGateAttribute>()
            .ShouldNotContain(gate => gate.Module == Module.General);

    [Fact]
    public void TheRunnersGate_IsOnlyOnCommandsOrCommandClasses()
        => _types.SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
                                                     | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(method => method.GetCustomAttribute<ModuleGateAttribute>() is not null)
            .Where(method => method.GetCustomAttribute<CommandAttribute>() is null)
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .ShouldBeEmpty();
}
