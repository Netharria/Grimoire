// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Trees;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The command belongs to a module, and runs only while that module is on (spec 3.1, section 2.4). Enforced by
///     <see cref="CommandRunner" /> before validation, not by DSharpPlus, so a failed lookup takes the boundary's
///     outage path. On a class, it covers every command in it. Unported commands use <c>[RequireModuleEnabled]</c>
///     instead; a command never has both.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
public sealed class ModuleGateAttribute(Module module) : Attribute
{
    public Module Module { get; } = module;

    /// <summary>
    ///     The nearest gate: on the command, then its parent groups, then the class that declares its method. None
    ///     when the command has no gate.
    /// </summary>
    internal static Option<Module> Of(Command command)
    {
        for (var current = command; current is not null; current = current.Parent)
            if (current.Attributes.OfType<ModuleGateAttribute>().FirstOrDefault() is { } gate)
                return gate.Module;
        return Optional(command.Method?.DeclaringType)
            .Bind(type => Optional(type.GetCustomAttributes(typeof(ModuleGateAttribute), true)
                .OfType<ModuleGateAttribute>().FirstOrDefault()))
            .Map(gate => gate.Module);
    }
}
