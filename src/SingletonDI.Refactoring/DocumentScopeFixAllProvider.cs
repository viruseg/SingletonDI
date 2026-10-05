using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace SingletonDI.Refactoring;

/// <summary>
/// Offers a fix-all provider over the current document only.
/// </summary>
/// <remarks>
/// A fix-all run over a document is handed the diagnostics the host already has for it, which
/// include the ones the generator reports. A wider scope asks the host for the diagnostics to fix
/// document by document, and the host answers from the compilation: the generator reports through
/// the generator driver, and a generator's diagnostics are not part of
/// <see cref="Compilation.GetDiagnostics"/>. The run therefore finds nothing, reports success, and
/// leaves the source untouched. There is no way for a code fix provider to supply the diagnostics
/// itself, because the method that collects them is internal to Roslyn.
/// <para>
/// Declaring the document scope only keeps the IDE offering a fix that works. The alternative,
/// declaring every scope, offers one that silently does nothing.
/// </para>
/// </remarks>
internal sealed class DocumentScopeFixAllProvider : FixAllProvider
{
    private static readonly FixAllScope[] DocumentOnly = [FixAllScope.Document];

    private readonly FixAllProvider _inner;

    /// <summary>
    /// Wraps <paramref name="inner"/> so that only the document scope is offered.
    /// </summary>
    /// <param name="inner">The fix-all provider that does the work.</param>
    internal DocumentScopeFixAllProvider(FixAllProvider inner)
    {
        _inner = inner;
    }

    /// <inheritdoc />
    public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() => DocumentOnly;

    /// <inheritdoc />
    public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext) => _inner.GetFixAsync(fixAllContext);
}