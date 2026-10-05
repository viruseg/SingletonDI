using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using SingletonDI.Generator;
using Xunit;

namespace SingletonDI.Tests;

internal sealed record CodeFixApplicationResult(
    Document Document,
    CodeAction Action,
    ImmutableArray<CodeAction> RegisteredActions);

internal static class CodeFixTestHarness
{
    internal static async Task<CodeFixApplicationResult> ApplyFirstAsync(
        string source,
        string diagnosticId,
        CodeFixProvider provider,
        string expectedTitle)
    {
        var workspace = await CreateWorkspaceAsync(source, diagnosticId);
        var document = workspace.Document;
        var diagnostic = Assert.Single(workspace.Diagnostics);
        var registeredActions = ImmutableArray.CreateBuilder<CodeAction>();
        var context = new CodeFixContext(
            document,
            diagnostic,
            (action, _) => registeredActions.Add(action),
            CancellationToken.None);

        await provider.RegisterCodeFixesAsync(context);
        if (registeredActions.Count == 0)
        {
            throw new InvalidOperationException($"No code fix was registered for {diagnosticId}.");
        }

        var action = registeredActions[0];
        if (!string.Equals(action.Title, expectedTitle, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Unexpected code fix title. Expected '{expectedTitle}', got '{action.Title}'.");
        }

        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var operation = operations.Single();
        operation.Apply(workspace.Workspace, CancellationToken.None);
        var changedDocument = workspace.Workspace.CurrentSolution.GetDocument(document.Id)!;
        return new CodeFixApplicationResult(changedDocument, action, registeredActions.ToImmutable());
    }

    /// <summary>
    /// Applies the first registered code fix and then runs the workspace formatter over the
    /// annotated ranges, the same way the IDE does when the fix is committed.
    /// </summary>
    /// <remarks>
    /// Use this instead of <see cref="ApplyFirstAsync"/> when the assertion depends on
    /// comments, documentation or formatting: <c>NormalizeWhitespace</c>-style comparison
    /// discards all of them and passes even when a fix deleted the documentation.
    /// </remarks>
    internal static async Task<Document> ApplyFirstAndFormatAsync(
        string source,
        string diagnosticId,
        CodeFixProvider provider,
        string expectedTitle)
    {
        var result = await ApplyFirstAsync(source, diagnosticId, provider, expectedTitle);
        var formatted = await Formatter.FormatAsync(result.Document, Formatter.Annotation)
            .ConfigureAwait(false);
        return formatted ?? throw new InvalidOperationException(
            "Formatting the fixed document produced no result.");
    }

    /// <summary>
    /// Runs the provider's own fix-all provider over every diagnostic of
    /// <paramref name="diagnosticId"/> in the document and returns the text the document has
    /// afterwards.
    /// </summary>
    /// <param name="source">The document text to fix.</param>
    /// <param name="diagnosticId">The diagnostic to fix everywhere it occurs.</param>
    /// <param name="provider">The code fix provider under test.</param>
    /// <param name="equivalenceKey">
    /// The equivalence key of the code action the IDE would run fix-all for. An IDE fixes all
    /// occurrences of one action, not of one provider, so the key selects which of a provider's
    /// actions the run stands for; Roslyn returns no fixes at all when it does not match.
    /// </param>
    /// <param name="scope">
    /// The scope the IDE offers the action for. An IDE offers the same action over the document, the
    /// project and the solution, and a fix-all provider can answer one and refuse another.
    /// </param>
    /// <param name="diagnosticsFromCompilation">
    /// Whether the diagnostics are re-acquired from the compilation, the way Roslyn's own
    /// <see cref="FixAllContext.DiagnosticProvider"/> does, instead of being handed over. The
    /// generator reports its diagnostics through the generator driver, not through the compilation,
    /// so this is the switch that separates the document scope from the project and solution ones.
    /// </param>
    /// <returns>The fixed document text.</returns>
    internal static async Task<string> ApplyFixAllAsync(
        string source,
        string diagnosticId,
        CodeFixProvider provider,
        string equivalenceKey,
        FixAllScope scope = FixAllScope.Document,
        bool diagnosticsFromCompilation = false)
    {
        var workspace = await CreateWorkspaceAsync(source, diagnosticId);
        var document = workspace.Document;
        var fixAllProvider = provider.GetFixAllProvider()
            ?? throw new InvalidOperationException(
                $"{provider.GetType().Name} returned no fix-all provider.");
        var context = new FixAllContext(
            document,
            (TextSpan?)null,
            provider,
            scope,
            equivalenceKey,
            [diagnosticId],
            diagnosticsFromCompilation
                ? new CompilationDiagnosticProvider()
                : new GeneratedDiagnosticProvider(workspace.Diagnostics),
            CancellationToken.None);

        var action = await fixAllProvider.GetFixAsync(context);
        if (action is null)
        {
            throw new InvalidOperationException(
                $"Fix-all for {diagnosticId} ('{equivalenceKey}') produced no code action.");
        }

        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var applyChanges = operations.OfType<ApplyChangesOperation>().SingleOrDefault();
        if (applyChanges is null)
        {
            throw new InvalidOperationException(
                $"Fix-all for {diagnosticId} did not produce a single document change.");
        }

        var fixedDocument = applyChanges.ChangedSolution.GetDocument(document.Id)
            ?? throw new InvalidOperationException(
                $"Fix-all for {diagnosticId} did not change the source document.");
        var text = await fixedDocument.GetTextAsync(CancellationToken.None);
        return text.ToString();
    }

    /// <summary>
    /// Stands in for the analysis a fix-all run asks the host for.
    /// </summary>
    /// <remarks>
    /// <see cref="FixAllContext.DiagnosticProvider"/> is public, so a test can build the context the
    /// IDE builds. The generator reports its diagnostics against its own compilation, and the batch
    /// fixer resolves a diagnostic to a document through the solution, so the harness compiles the
    /// very syntax tree the workspace document holds.
    /// </remarks>
    private sealed class GeneratedDiagnosticProvider(ImmutableArray<Diagnostic> diagnostics)
        : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
    }

    /// <summary>
    /// Answers the way a host that does not override <see cref="FixAllContext.DiagnosticProvider"/>
    /// does: from the compilation. The generator reports its diagnostics through the generator
    /// driver rather than through the compilation, so a run that re-acquires them this way cannot
    /// see a single one of ours.
    /// </summary>
    private sealed class CompilationDiagnosticProvider : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken)
        {
            var compilation = await document.Project.GetCompilationAsync(cancellationToken)
                .ConfigureAwait(false);
            return compilation is null
                ? []
                : compilation.GetDiagnostics(cancellationToken).Where(item => item.Location.IsInSource);
        }

        public override async Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            return compilation is null ? [] : compilation.GetDiagnostics(cancellationToken);
        }

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            return compilation is null ? [] : compilation.GetDiagnostics(cancellationToken);
        }
    }

    private static async Task<CodeFixWorkspace> CreateWorkspaceAsync(
        string source,
        string diagnosticId)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var references = CreateReferences();

        var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId("CodeFixTestProject");
        var documentId = DocumentId.CreateNewId(projectId, "Source.cs");
        var projectInfo = ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                "CodeFixTestProject",
                "CodeFixTestAssembly",
                LanguageNames.CSharp)
            .WithMetadataReferences(references)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithParseOptions(parseOptions);
        var solution = workspace.CurrentSolution
            .AddProject(projectInfo)
            .AddDocument(documentId, "Source.cs", SourceText.From(source));
        var document = solution.GetDocument(documentId)!;
        var documentTree = (await document.GetSyntaxTreeAsync(CancellationToken.None))!;

        // The compilation takes the workspace document's own tree, so the generator's diagnostics
        // point at the very tree a fix-all run resolves them through.
        var compilation = CSharpCompilation.Create(
            "CodeFixTestAssembly",
            [documentTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new ISourceGenerator[] { new SingletonDIGenerator().AsSourceGenerator() },
            additionalTexts: Array.Empty<AdditionalText>(),
            parseOptions: parseOptions,
            optionsProvider: null,
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: false,
                baseDirectory: null));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var generatorDiagnostics);
        var diagnostics = generatorDiagnostics
            .Where(item => item.Id == diagnosticId)
            .ToImmutableArray();

        return new CodeFixWorkspace(workspace, document, diagnostics);
    }

    private static IReadOnlyList<MetadataReference> CreateReferences()
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(SingletonDI.Attributes.SingletonDIProvideAttribute).Assembly.Location)
        };
        var assemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var assemblyName in new[]
                 {
                     "System.Runtime",
                     "System.Runtime.CompilerServices",
                     "System.Threading.Tasks",
                     "System.Collections",
                     "System.Linq",
                     "netstandard"
                 })
        {
            var path = Path.Combine(assemblyPath, assemblyName + ".dll");
            if (File.Exists(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return references;
    }

    private sealed record CodeFixWorkspace(
        AdhocWorkspace Workspace,
        Document Document,
        ImmutableArray<Diagnostic> Diagnostics);
}
