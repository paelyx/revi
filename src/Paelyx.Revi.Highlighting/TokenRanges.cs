using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.Highlighting;

internal sealed class TokenRanges(TextSpan[] lines, CancellationToken cancellation)
{
    private readonly List<HighlightSpan>?[] _spans = new List<HighlightSpan>?[lines.Length];
    private int _row;

    public static void Extract(SyntaxNode root, TextSpan[] lines, Span<ImmutableArray<HighlightSpan>> rows, CancellationToken token)
    {
        var ranges = new TokenRanges(lines, token);
        var window = TextSpan.FromBounds(lines[0].Start, lines[^1].End);
        // Full spans include leading and trailing trivia, even on a token outside the viewport.
        foreach (var syntax in root.DescendantTokens(window))
        {
            token.ThrowIfCancellationRequested();
            ranges.AddTrivia(syntax.LeadingTrivia);
            ranges.AddToken(syntax);
            ranges.AddTrivia(syntax.TrailingTrivia);
        }

        for (var i = 0; i < rows.Length; i++)
            rows[i] = ranges._spans[i] is { } spans ? [.. spans] : [];
    }

    private void AddTrivia(SyntaxTriviaList trivia)
    {
        foreach (var item in trivia)
        {
            cancellation.ThrowIfCancellationRequested();
            if (item.FullSpan.End <= lines[0].Start)
                continue;
            if (item.FullSpan.Start >= lines[^1].End)
                break;
            if (item.IsDirective)
                Add(item.Span, HighlightKind.Directive);
            else if (item.IsKind(SyntaxKind.SingleLineCommentTrivia))
                Add(item.Span, HighlightKind.LineComment);
            else if (item.Kind() is SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia
                or SyntaxKind.DisabledTextTrivia)
                Add(item.FullSpan, HighlightKind.Comment);
            else if (item.IsKind(SyntaxKind.SkippedTokensTrivia) && item.GetStructure() is { } skipped)
                foreach (var token in skipped.DescendantTokens())
                    AddToken(token);
        }
    }

    private void AddToken(SyntaxToken token)
    {
        if (token.IsMissing)
            return;
        HighlightKind? kind = token.Kind() switch
        {
            SyntaxKind.IdentifierToken => IdentifierKind(token),
            SyntaxKind.CharacterLiteralToken => HighlightKind.Character,
            SyntaxKind.NumericLiteralToken => HighlightKind.Number,
            SyntaxKind.StringLiteralToken or SyntaxKind.Utf8StringLiteralToken
                or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
                or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
                or SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken
                or SyntaxKind.InterpolatedSingleLineRawStringStartToken or SyntaxKind.InterpolatedMultiLineRawStringStartToken
                or SyntaxKind.InterpolatedStringTextToken or SyntaxKind.InterpolatedStringEndToken
                or SyntaxKind.InterpolatedRawStringEndToken => HighlightKind.StringLiteral,
            var type when SyntaxFacts.IsKeywordKind(type) => HighlightKind.Keyword,
            _ => null
        };
        if (kind is { } category)
            Add(token.Span, category);
    }

    private static HighlightKind? IdentifierKind(SyntaxToken token)
    {
        switch (token.Parent)
        {
            case MethodDeclarationSyntax or LocalFunctionStatementSyntax:
                return HighlightKind.Method;
            case PropertyDeclarationSyntax or VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax }:
                return HighlightKind.Member;
            case IdentifierNameSyntax { IsVar: true } name when token.Text == "var"
                && (name.Parent is VariableDeclarationSyntax { Parent: not FieldDeclarationSyntax }
                    or DeclarationExpressionSyntax or ForEachStatementSyntax or RefTypeSyntax):
                return HighlightKind.Keyword;
            case SimpleNameSyntax simple:
                // Only the invoked name is known syntactically. Receivers may be types, locals or members.
                var target = simple.Parent switch
                {
                    MemberAccessExpressionSyntax member when member.Name == simple => member,
                    MemberBindingExpressionSyntax binding => (ExpressionSyntax)binding,
                    _ => simple
                };
                if (target.Parent is InvocationExpressionSyntax invocation && invocation.Expression == target)
                    return HighlightKind.Method;
                break;
        }
        return null;
    }

    private void Add(TextSpan span, HighlightKind kind)
    {
        if (span.IsEmpty)
            return;
        while (_row < lines.Length && lines[_row].End <= span.Start)
            _row++;
        for (var i = _row; i < lines.Length && lines[i].Start < span.End; i++)
        {
            var line = lines[i];
            var start = Math.Max(0, span.Start - line.Start);
            var end = Math.Min(line.Length, span.End - line.Start);
            if (start >= end)
                continue;
            var list = _spans[i] ??= [];
            if (list.Count > 0 && list[^1].End == start && list[^1].Kind == kind)
                list[^1] = list[^1] with { End = end };
            else
                list.Add(new(start, end, kind));
        }
    }
}
