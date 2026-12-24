// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.CodeShape;

public sealed class CodeShapeTests
{
    [Fact]
    public void NoMemberNestsDeeperThanTheLimit() =>
        SourceFiles
            .All.SelectMany(CodeShape.Members)
            .Select(member => (Member: member, Depth: CodeShape.Depth(member)))
            .Where(measured => measured.Depth > CodeShape.MaxDepth)
            .Select(measured =>
                $"{SourceFiles.Where(measured.Member)} {CodeShape.NameOf(measured.Member)} ({measured.Depth})"
            )
            .ShouldBeEmpty();

    [Fact]
    public void NoUnionCaseIsWidenedByACastOrATypedLambda()
    {
        var unions = SourceFiles
            .All.SelectMany(CodeShape.Unions)
            .Select(union => union.Identifier.Text)
            .ToHashSet();
        SourceFiles
            .All.SelectMany(root => CodeShape.Widenings(root, unions))
            .Select(node => $"{SourceFiles.Where(node)} {node}")
            .ShouldBeEmpty();
    }

    [Fact]
    public void EveryUnionDeclaresAs() =>
        SourceFiles
            .All.Where(root =>
                !SourceFiles.Where(root).StartsWith("Grimoire.Migrations", StringComparison.Ordinal)
            )
            .SelectMany(CodeShape.Unions)
            .Where(union => !CodeShape.DeclaresAs(union))
            .Select(union => $"{SourceFiles.Where(union)} {union.Identifier.Text}")
            .ShouldBeEmpty();

    [Theory]
    [InlineData("int M() => a ? b ? 1 : 2 : 3;", 0)]
    [InlineData("void M() { if (a) { F(); } else if (b) { G(); } else { H(); } }", 1)]
    [InlineData("void M() { if (a) F(x => x); }", 2)]
    [InlineData("int M() => x switch { 1 => F(y => y), _ => 0 };", 2)]
    [InlineData("void M() { foreach (var x in xs) { try { F(); } catch { G(); } } }", 2)]
    [InlineData("void M() { void L() { F(x => x); } }", 2)]
    [InlineData("object M() => F(x => G(y => H(z => z)));", 3)]
    [InlineData("object M() => F(x => G(y => H(z => I(w => w))));", 4)]
    public void DepthCountsLambdasArmsAndBodies(string member, int depth) =>
        CodeShape
            .Depth(
                CodeShape.Members(CodeShape.Parse($"class C {{ {member} }}")).ShouldHaveSingleItem()
            )
            .ShouldBe(depth);

    [Theory]
    [InlineData("object M() => (U)new U.A();", 1)]
    [InlineData("object M() => (U)(new A());", 1)]
    [InlineData("object M() => F(U (x) => new U.A());", 1)]
    [InlineData("object M() => new U.A().As();", 0)]
    [InlineData("object M() => (U)x;", 0)]
    [InlineData("object M() => (int)new A();", 0)]
    public void WideningsAreCastsOfNewValuesAndTypedLambdas(string member, int count) =>
        CodeShape
            .Widenings(CodeShape.Parse($"class C {{ {member} }}"), new HashSet<string> { "U" })
            .Count()
            .ShouldBe(count);

    [Theory]
    [InlineData("closed record U { public U As() => this; }", true)]
    [InlineData("closed record U<T> { public U<T> As() => this; }", true)]
    [InlineData("closed record U { }", false)]
    [InlineData("closed record U { public object As() => this; }", false)]
    public void DeclaresAsWantsTheUnionsOwnType(string union, bool declares) =>
        CodeShape.DeclaresAs(CodeShape.Unions(CodeShape.Parse(union)).Single()).ShouldBe(declares);
}
