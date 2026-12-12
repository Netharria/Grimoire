// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Grimoire.Data.Conventions;

/// <summary>
///     Lets a context without a runtime context's <c>DbSet</c>s build the same model: it registers each <c>DbSet</c>'s
///     entity type and names its table after the property, as EF does for a context with the <c>DbSet</c>s.
/// </summary>
internal static class EntitySetConventions
{
    /// <summary>Registers the entity type of every <c>DbSet</c> property on <paramref name="contextType" />.</summary>
    public static ModelBuilder AddEntitySetsOf(this ModelBuilder modelBuilder, Type contextType)
    {
        foreach (var (_, entityType) in EntitySets(contextType))
            modelBuilder.Entity(entityType);
        return modelBuilder;
    }

    /// <summary>
    ///     Names each root entity type's table after its <c>DbSet</c> property, as EF's table-name-from-DbSet
    ///     convention does. A type mapped to a view keeps no table, as with the convention. Call after the
    ///     configurations.
    /// </summary>
    public static ModelBuilder NameTablesAfterEntitySetsOf(this ModelBuilder modelBuilder, Type contextType)
    {
        foreach (var (name, clrType) in EntitySets(contextType))
            if (modelBuilder.Model.FindEntityType(clrType) is IConventionEntityType { BaseType: null } entityType
                && entityType.GetViewName() is null)
                entityType.Builder.ToTable(name);

        return modelBuilder;
    }

    /// <summary>
    ///     Names every key, index and foreign key of the entity types <paramref name="include" /> picks explicitly,
    ///     with the name it has at this point: its configuration's, or else EF's default. An explicit name is left as
    ///     it is. Call last.
    /// </summary>
    public static ModelBuilder FixConstraintNames(this ModelBuilder modelBuilder, Func<Type, bool> include)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(entityType => include(entityType.ClrType) && entityType.GetTableName() is not null)
                     .ToList())
        {
            foreach (var key in entityType.GetDeclaredKeys())
                key.SetName(key.GetName()!);
            foreach (var index in entityType.GetDeclaredIndexes())
                index.SetDatabaseName(index.GetDatabaseName()!);
            foreach (var foreignKey in entityType.GetDeclaredForeignKeys())
                foreignKey.SetConstraintName(foreignKey.GetConstraintName()!);
        }

        return modelBuilder;
    }

    private static IEnumerable<(string Name, Type EntityType)> EntitySets(Type contextType)
        => contextType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.PropertyType.IsGenericType
                               && property.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(property => (property.Name, property.PropertyType.GetGenericArguments()[0]));
}
