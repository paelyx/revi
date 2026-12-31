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

    public static HighlightLines? TryEdit(HighlightLines colors, DocumentChange change, string updatedLine)
    {
        var line = change.Start.Line;
        var spans = colors[line];
        // Bound both the scan and the immutable copy on the input thread.
        if (line != change.End.Line || change.LineDelta != 0 || spans.Length > 512 || change.Inserted.Length > 1024
            || change.Inserted.AsSpan().ContainsAny("\r\n\u0085\u2028\u2029"))
            return null;

        var delta = change.Inserted.Length - (change.End.Column - change.Start.Column);
        for (var i = 0; i < spans.Length; i++)
        {
            var span = spans[i];
            if (change.Start.Column < span.Start)
                break;
            if (change.End.Column > span.End || !CanResize(span, change.Start.Column, updatedLine, delta))
                continue;

            if (delta == 0)
                return colors;
            var edited = spans.ToBuilder();
            edited[i] = span with { End = span.End + delta };
            for (var j = i + 1; j < spans.Length; j++)
                edited[j] = new(spans[j].Start + delta, spans[j].End + delta, spans[j].Kind);
            return new(colors.FirstLine, colors.Lines.SetItem(line - colors.FirstLine, edited.MoveToImmutable()));
        }
        return null;
    }

    private static bool CanResize(HighlightSpan span, int start, string line, int delta)
    {
        var end = span.End + delta;
        if (span.Kind == HighlightKind.LineComment)
        {
            // Preserve the delimiter and avoid turning //// into a documentation comment.
            return start >= span.Start + 2 && end == line.Length && !line.AsSpan(span.Start).StartsWith("///");
        }

        // Keep the first character (including any @ escape) and the original token boundary.
        if (start == span.Start || end <= span.Start || end - span.Start > 128)
            return false;
        var text = line.AsSpan(span.Start, end - span.Start);
        if (span.Kind == HighlightKind.Number)
            return !text.ContainsAnyExceptInRange('0', '9')
                && (end == line.Length || !SyntaxFacts.IsIdentifierPartCharacter(line[end]));

        if (span.Kind is not (HighlightKind.Local or HighlightKind.Member or HighlightKind.Method)
            || !char.IsAsciiLetter(text[0]))
            return false;
        // The lexer can absorb a UTF-8 suffix into the preceding string literal.
        if (span.Start > 0 && line[span.Start - 1] == '"' && text is ['u' or 'U', '8', ..])
            return false;
        foreach (var ch in text)
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_')
                return false;
        var name = text.ToString();
        return SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None && SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.None;
    }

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
            if (item.IsDirective && item.GetStructure() is DirectiveTriviaSyntax directive)
                AddDirective(directive);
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

    private void AddDirective(DirectiveTriviaSyntax directive)
    {
        var start = directive.SpanStart;
        foreach (var trivia in directive.DescendantTrivia())
        {
            if (trivia.Kind() is not (SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia))
                continue;
            Add(TextSpan.FromBounds(start, trivia.SpanStart), HighlightKind.Directive);
            Add(trivia.Span, trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ? HighlightKind.LineComment : HighlightKind.Comment);
            start = trivia.Span.End;
        }
        Add(TextSpan.FromBounds(start, directive.Span.End), HighlightKind.Directive);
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
            case VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax }:
                // Keep the token boundaries for edits even though locals use the base color.
                return HighlightKind.Local;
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
                {
                    if (target is IdentifierNameSyntax && token.Text == "nameof"
                        && invocation.ArgumentList.Arguments is [{ NameColon: null } argument]
                        && argument.RefKindKeyword.IsKind(SyntaxKind.None))
                        return null;
                    return HighlightKind.Method;
                }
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
