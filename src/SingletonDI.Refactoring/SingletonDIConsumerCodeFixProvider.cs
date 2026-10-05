using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SingletonDI.Refactoring;

/// <summary>
/// Provides code fixes for Consumer-related diagnostics:
/// - DM0010: Removes duplicate type from SingletonDIConsume attribute
/// - DM0036: Removes a dependency the consumer never uses from SingletonDIConsume attribute
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SingletonDIConsumerCodeFixProvider))]
[Shared]
public class SingletonDIConsumerCodeFixProvider : CodeFixProvider
{
    /// <summary>
    /// Diagnostic IDs that this provider can fix.
    /// </summary>
    private const string DM0010 = "DM0010";
    private const string DM0036 = "DM0036";

    private const string DM0010Title = "Remove duplicate type";
    private const string DM0036Title = "Remove unused dependency";

    /// <summary>
    /// Fixes every diagnostic of a document in one pass, because the batch fixer cannot.
    /// </summary>
    /// <remarks>
    /// The batch fixer applies each single fix to the same original document and then merges the
    /// resulting text changes, dropping every change that overlaps one it has already accepted.
    /// Removing an argument from a consume attribute takes the separator comma that joined it to its
    /// neighbour with it, so two diagnostics on one attribute - a third duplicate, or a second
    /// dependency nothing reads - produce overlapping changes and the run drops the second one. Two
    /// attributes that empty out rewrite the same type declaration and collide the same way.
    /// Collecting the flagged arguments per declaration and rewriting each declaration once leaves no
    /// overlap for the merge to resolve, which is what a fix-all run needs to be able to do.
    /// </remarks>
    private static readonly FixAllProvider DeclarationFixAllProvider = new DocumentScopeFixAllProvider(
        FixAllProvider.Create(
            static async (context, document, diagnostics) => await RemoveDependenciesAsync(
                document,
                diagnostics,
                context.CancellationToken).ConfigureAwait(false)));

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(DM0010, DM0036);

    /// <inheritdoc />
    public override FixAllProvider? GetFixAllProvider() => DeclarationFixAllProvider;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan);

            // The diagnostic location points to the type inside typeof expression
            // We need to find the containing attribute argument
            var typeOfExpression = node.FirstAncestorOrSelf<TypeOfExpressionSyntax>();
            if (typeOfExpression is null)
                continue;

            var attributeArgument = typeOfExpression.Parent as AttributeArgumentSyntax;
            if (attributeArgument is null)
                continue;

            var attributeSyntax = attributeArgument.FirstAncestorOrSelf<AttributeSyntax>();
            if (attributeSyntax is null)
                continue;

            var title = diagnostic.Id switch
            {
                DM0010 => DM0010Title,
                DM0036 => DM0036Title,
                _ => null
            };
            if (title is null)
                continue;

            var action = CodeAction.Create(
                title,
                ct => RemoveDependenciesAsync(context.Document, [attributeArgument], ct),
                title);

            context.RegisterCodeFix(action, diagnostic);
        }
    }

    private static async Task<Document> RemoveDependenciesAsync(
        Document document,
        ImmutableArray<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;

        var builder = ImmutableArray.CreateBuilder<AttributeArgumentSyntax>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Id is not (DM0010 or DM0036))
                continue;

            var node = root.FindNode(diagnostic.Location.SourceSpan);
            if (node.FirstAncestorOrSelf<TypeOfExpressionSyntax>()?.Parent is AttributeArgumentSyntax argument)
            {
                builder.Add(argument);
            }
        }

        return await RemoveDependenciesAsync(document, builder.ToImmutable(), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Removes every listed argument from the consume attribute that declares it, and that attribute
    /// once it declares nothing: a consumer that lists no type is a consumer that generates nothing,
    /// so leaving an empty attribute behind would trade one redundant type for a redundant attribute.
    /// </summary>
    /// <param name="document">The document to fix. It is left untouched.</param>
    /// <param name="argumentsToRemove">The arguments to remove, taken from the document's own tree.</param>
    /// <param name="cancellationToken">The token to observe.</param>
    /// <returns>
    /// The document without those arguments, or the same document when none of them is declared by a
    /// type in it.
    /// </returns>
    private static async Task<Document> RemoveDependenciesAsync(
        Document document,
        ImmutableArray<AttributeArgumentSyntax> argumentsToRemove,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || argumentsToRemove.IsEmpty)
            return document;

        var declarations = argumentsToRemove
            .Select(argument => argument.FirstAncestorOrSelf<TypeDeclarationSyntax>())
            .OfType<TypeDeclarationSyntax>()
            .Distinct()
            .ToImmutableArray();
        if (declarations.IsEmpty)
            return document;

        var newRoot = root.ReplaceNodes(
            declarations,
            (original, _) => RemoveFromDeclaration(original, argumentsToRemove));
        return document.WithSyntaxRoot(newRoot);
    }

    /// <summary>
    /// Removes the flagged arguments from every consume attribute of one declaration.
    /// </summary>
    /// <remarks>
    /// A removed attribute list hands its leading trivia - the line breaks, the documentation comment
    /// and the <c>#region</c> that stood in front of it - to whatever now occupies its place: the
    /// next attribute list, or the token the declaration starts with. Dropping that trivia instead
    /// would take a documented declaration's documentation with it.
    /// </remarks>
    private static TypeDeclarationSyntax RemoveFromDeclaration(
        TypeDeclarationSyntax typeDeclaration,
        ImmutableArray<AttributeArgumentSyntax> argumentsToRemove)
    {
        var flagged = argumentsToRemove
            .Where(argument => ReferenceEquals(argument.FirstAncestorOrSelf<TypeDeclarationSyntax>(), typeDeclaration))
            .ToImmutableHashSet();
        if (flagged.IsEmpty)
            return typeDeclaration;

        var survivingLists = SyntaxFactory.List<AttributeListSyntax>();
        var changed = false;
        var inheritedTrivia = default(SyntaxTriviaList);
        foreach (var attributeList in typeDeclaration.AttributeLists)
        {
            var updated = RemoveFromAttributeList(attributeList, flagged);
            var leading = attributeList.GetLeadingTrivia();
            if (updated is null)
            {
                changed = true;
                inheritedTrivia = inheritedTrivia.AddRange(leading);
                continue;
            }

            if (inheritedTrivia.Count > 0)
            {
                leading = inheritedTrivia.AddRange(leading);
                inheritedTrivia = default;
            }

            changed |= !ReferenceEquals(updated, attributeList);
            survivingLists = survivingLists.Add(updated.WithLeadingTrivia(leading));
        }

        if (!changed)
            return typeDeclaration;

        if (survivingLists.Count > 0)
            return typeDeclaration.WithAttributeLists(survivingLists);

        // Nothing survives, so every list is gone and the last one still has to hand its leading
        // trivia to the declaration. Taking them last to first passes it along the chain; the trivia
        // collected above is dropped because this path hands each list's own trivia on instead.
        var emptied = typeDeclaration;
        for (var index = typeDeclaration.AttributeLists.Count - 1; index >= 0; index--)
        {
            emptied = CodeFixFormatting.RemoveAttributeList(emptied, emptied.AttributeLists[index]);
        }

        return emptied;
    }

    /// <summary>
    /// Applies the removals to the consume attributes of one attribute list.
    /// </summary>
    /// <param name="attributeList">The list to rewrite. It is left untouched.</param>
    /// <param name="flagged">The arguments to remove, or a subset of them.</param>
    /// <returns>
    /// The rewritten list, the same list when it declares nothing flagged, or
    /// <see langword="null"/> when nothing in it survives.
    /// </returns>
    /// <remarks>
    /// The decisions are taken from the untouched list and then applied by position. A removal
    /// returns a rebuilt list whose nodes are fresh instances of the same arguments, so a node taken
    /// from an earlier list cannot be found in the current one, and every lookup below therefore
    /// reads the list as it stands. Narrowing runs first because it keeps the number of attributes,
    /// and the attributes are then dropped left to right, where the only node a removal rebuilds is
    /// the neighbour to its left - never one still waiting to be removed.
    /// </remarks>
    private static AttributeListSyntax? RemoveFromAttributeList(
        AttributeListSyntax attributeList,
        ImmutableHashSet<AttributeArgumentSyntax> flagged)
    {
        var attributes = attributeList.Attributes;
        var narrowed = new Dictionary<int, AttributeArgumentListSyntax>();
        var emptied = new List<int>();
        for (var index = 0; index < attributes.Count; index++)
        {
            var argumentList = attributes[index].ArgumentList;
            if (argumentList is null)
                continue;

            var flaggedCount = argumentList.Arguments.Count(flagged.Contains);
            if (flaggedCount == 0)
                continue;

            // DM0010 is reported for every duplicate after the first one, so a duplicate never
            // empties an attribute, and neither does an attribute that keeps a type in use.
            if (flaggedCount < argumentList.Arguments.Count)
            {
                narrowed[index] = RemoveFlaggedArguments(argumentList, flagged);
            }
            else
            {
                emptied.Add(index);
            }
        }

        if (narrowed.Count == 0 && emptied.Count == 0)
            return attributeList;

        if (emptied.Count == attributes.Count)
            return null;

        var current = attributeList;
        foreach (var pair in narrowed.OrderBy(entry => entry.Key))
        {
            var attribute = current.Attributes[pair.Key];
            current = current.WithAttributes(
                current.Attributes.Replace(attribute, attribute.WithArgumentList(pair.Value)));
        }

        var removedBefore = 0;
        foreach (var index in emptied)
        {
            var position = index - removedBefore;
            current = CodeFixFormatting.RemoveAttribute(current, current.Attributes[position]);
            removedBefore++;
        }

        return current;
    }

    /// <summary>
    /// Removes the flagged arguments from an argument list that keeps at least one of them.
    /// </summary>
    /// <remarks>
    /// The arguments are taken last to first, so the positions still to the left keep their meaning,
    /// and each one is taken from the list as it stands because a removal rebuilds it. Going by
    /// position rather than by node is what makes a second removal possible at all.
    /// <para>
    /// The list removal already carries the removed argument's trivia onto its neighbour and drops
    /// the separator that joined them, so the result is well formed without being formatted. Nothing
    /// here is marked for formatting: annotating the list or the attribute would re-lay out the whole
    /// attribute and rewrite the spacing the user wrote inside the parentheses.
    /// </para>
    /// </remarks>
    private static AttributeArgumentListSyntax RemoveFlaggedArguments(
        AttributeArgumentListSyntax argumentList,
        ImmutableHashSet<AttributeArgumentSyntax> flagged)
    {
        var removeAt = argumentList.Arguments.Select(flagged.Contains).ToArray();
        var arguments = argumentList.Arguments;
        for (var index = removeAt.Length - 1; index >= 0; index--)
        {
            if (removeAt[index])
            {
                arguments = arguments.Remove(arguments[index]);
            }
        }

        return argumentList.WithArguments(arguments);
    }
}