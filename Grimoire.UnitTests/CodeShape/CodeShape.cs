// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Grimoire.UnitTests.CodeShape;

/// <summary>
///     The shape rules for the repository's code: how deeply a member nests, and how a union case is widened to its
///     union.
/// </summary>
internal static class CodeShape
{
    /// <summary>The deepest a member may nest.</summary>
    public const int MaxDepth = 3;

    /// <summary>The members whose depth is measured: methods, constructors, operators, properties, fields, top-level statements.</summary>
    public static IEnumerable<MemberDeclarationSyntax> Members(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<MemberDeclarationSyntax>()
            .Where(member =>
                member
                    is BaseMethodDeclarationSyntax
                        or BasePropertyDeclarationSyntax
                        or FieldDeclarationSyntax
                        or GlobalStatementSyntax
            );

    /// <summary>
    ///     How many levels the member's deepest node is inside: lambdas, anonymous methods, local functions, switch
    ///     arms and sections, and the bodies of <c>if</c>, <c>else</c>, loops, <c>using</c>, <c>lock</c> and
    ///     <c>try</c>. An <c>else if</c> counts once; a ternary doesn't count.
    /// </summary>
    public static int Depth(SyntaxNode member) =>
        member
            .DescendantNodes()
            .Select(node =>
                node.AncestorsAndSelf().TakeWhile(level => level != member).Count(IsLevel)
            )
            .DefaultIfEmpty(0)
            .Max();

    private static bool IsLevel(SyntaxNode node) =>
        node switch
        {
            AnonymousFunctionExpressionSyntax
            or LocalFunctionStatementSyntax
            or SwitchExpressionArmSyntax
            or SwitchSectionSyntax => true,
            StatementSyntax statement => IsBody(statement),
            _ => false,
        };

    private static bool IsBody(StatementSyntax statement) =>
        statement.Parent switch
        {
            ElseClauseSyntax => statement is not IfStatementSyntax,
            IfStatementSyntax
            or ForStatementSyntax
            or ForEachStatementSyntax
            or WhileStatementSyntax
            or DoStatementSyntax
            or UsingStatementSyntax
            or LockStatementSyntax
            or TryStatementSyntax
            or CatchClauseSyntax
            or FinallyClauseSyntax => true,
            _ => false,
        };

    /// <summary>The names of the <c>closed</c> records: the unions.</summary>
    public static IEnumerable<RecordDeclarationSyntax> Unions(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<RecordDeclarationSyntax>()
            .Where(record => record.Modifiers.Any(modifier => modifier.Text == "closed"));

    /// <summary>Whether the union declares <c>As()</c>, returning itself.</summary>
    public static bool DeclaresAs(RecordDeclarationSyntax union) =>
        union
            .Members.OfType<MethodDeclarationSyntax>()
            .Any(method =>
                method.Identifier.Text == "As"
                && method.ParameterList.Parameters.Count == 0
                && method.ReturnType.ToString() == SelfType(union)
            );

    private static string SelfType(RecordDeclarationSyntax union) =>
        union.TypeParameterList is { } parameters
            ? union.Identifier.Text
                + "<"
                + string.Join(
                    ", ",
                    parameters.Parameters.Select(parameter => parameter.Identifier.Text)
                )
                + ">"
            : union.Identifier.Text;

    /// <summary>
    ///     Casts of a new value to a union (<c>(Union)new Union.Case()</c>) and lambdas typed as a union
    ///     (<c>Union (x) => …</c>): widenings that <c>As()</c> does instead.
    /// </summary>
    public static IEnumerable<SyntaxNode> Widenings(SyntaxNode root, IReadOnlySet<string> unions) =>
        root.DescendantNodes()
            .Where(node =>
                node switch
                {
                    CastExpressionSyntax cast => unions.Contains(NameOf(cast.Type))
                        && Unwrapped(cast.Expression) is BaseObjectCreationExpressionSyntax,
                    ParenthesizedLambdaExpressionSyntax { ReturnType: { } type } => unions.Contains(
                        NameOf(type)
                    ),
                    _ => false,
                }
            );

    private static ExpressionSyntax Unwrapped(ExpressionSyntax expression) =>
        expression is ParenthesizedExpressionSyntax parenthesized
            ? Unwrapped(parenthesized.Expression)
            : expression;

    private static string NameOf(TypeSyntax type) =>
        type switch
        {
            QualifiedNameSyntax qualified => NameOf(qualified.Right),
            SimpleNameSyntax simple => simple.Identifier.Text,
            _ => type.ToString(),
        };

    /// <summary>The member's name, for a report.</summary>
    public static string NameOf(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax method => method.Identifier.Text,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.Text,
            PropertyDeclarationSyntax property => property.Identifier.Text,
            FieldDeclarationSyntax field => string.Join(
                ", ",
                field.Declaration.Variables.Select(variable => variable.Identifier.Text)
            ),
            GlobalStatementSyntax => "top-level statement",
            _ => member.Kind().ToString(),
        };

    /// <summary>Parses a snippet as the code shape rules see a file.</summary>
    public static SyntaxNode Parse(string code, string path = "") =>
        CSharpSyntaxTree
            .ParseText(code, new CSharpParseOptions(LanguageVersion.Preview), path)
            .GetRoot();
}
