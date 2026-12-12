using NUnit.Framework;
using Toren.App.Diagnostics.Services;
using Toren.App.Editor.Contracts;
using Toren.App.Editor.Models;
using Toren.Core.Results;
using Toren.Language.CSharp.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.UnitTests.Diagnostics;

[TestFixture]
public sealed class WorkspaceDiagnosticsCoordinatorTests
{
    [Test]
    public async Task ScanCombinesProjectAwareAndLooseFileDiagnostics()
    {
        var alphaPath = Path.GetFullPath("Alpha.cs");
        var betaPath = Path.GetFullPath("Beta.cs");
        var loosePath = Path.GetFullPath("Loose.cs");
        var projectDocuments = new[]
        {
            new CSharpSourceDocument(alphaPath, "namespace Demo; public sealed class Alpha { }"),
            new CSharpSourceDocument(betaPath, "namespace Demo; public sealed class Beta { }"),
        };
        var projectContext = new CSharpWorkspaceProjectContext(
            new CSharpSemanticContext(alphaPath, projectDocuments),
            [alphaPath, betaPath]);
        var semanticProvider = new FakeSemanticContextProvider(
            new CSharpWorkspaceSemanticContexts(
                [projectContext],
                [new CSharpSourceDocument(loosePath, "public sealed class Loose")])) ;
        var workspaceService = new FakeWorkspaceDiagnosticService(betaPath);
        var syntaxService = new FakeSyntaxService();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            semanticProvider,
            workspaceService,
            syntaxService);

        var result = await coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), []);

        Assert.That(result, Is.Not.Null);
        var documentDiagnostics = result!.DocumentDiagnostics;
        Assert.Multiple(() =>
        {
            Assert.That(documentDiagnostics, Has.Count.EqualTo(3));
            Assert.That(result.WorkspaceDiagnostics, Is.Empty);
            Assert.That(workspaceService.CallCount, Is.EqualTo(1));
            Assert.That(syntaxService.CallCount, Is.EqualTo(1));
            Assert.That(documentDiagnostics.Single(item => item.FilePath == alphaPath).Diagnostics, Is.Empty);
            Assert.That(
                documentDiagnostics.Single(item => item.FilePath == betaPath).Diagnostics.Single().Id,
                Is.EqualTo("CS0103"));
            Assert.That(
                documentDiagnostics.Single(item => item.FilePath == loosePath).Diagnostics.Single().Id,
                Is.EqualTo("CS1002"));
        });
    }

    [Test]
    public async Task ProjectSystemFailureIsSurfacedAlongsideSyntaxFallback()
    {
        var loosePath = Path.GetFullPath("Loose.cs");
        var projectSystemError = OperationError.Create(
            "workspace.project.metadata.evaluate.failed",
            "Could not evaluate project metadata: restore assets are unavailable.");
        var semanticProvider = new FakeSemanticContextProvider(
            new CSharpWorkspaceSemanticContexts(
                [],
                [new CSharpSourceDocument(loosePath, "public sealed class Loose")],
                projectSystemError));
        var workspaceService = new FakeWorkspaceDiagnosticService(loosePath);
        var syntaxService = new FakeSyntaxService();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            semanticProvider,
            workspaceService,
            syntaxService);

        var result = await coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), []);

        Assert.That(result, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(result!.DocumentDiagnostics, Has.Count.EqualTo(1));
            Assert.That(result.WorkspaceDiagnostics, Has.Count.EqualTo(1));
            Assert.That(result.WorkspaceDiagnostics[0].Code, Is.EqualTo(projectSystemError.Code));
            Assert.That(result.WorkspaceDiagnostics[0].Message, Is.EqualTo(projectSystemError.Message));
            Assert.That(result.WorkspaceDiagnostics[0].Source, Is.EqualTo("Project system"));
            Assert.That(syntaxService.CallCount, Is.EqualTo(1));
            Assert.That(workspaceService.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task ProjectsRunConcurrentlyButNeverAboveTheLimit()
    {
        var projects = CreateProjects("A", "B", "C", "D", "E");
        var service = new ControlledWorkspaceDiagnosticService();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            new FakeSemanticContextProvider(projects),
            service,
            new FakeSyntaxService(),
            maxConcurrentProjects: 2);

        var analysis = coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), []);
        await service.WaitForStartedAsync(2);
        await Task.Delay(100);

        Assert.That(service.Started, Has.Count.EqualTo(2), "a third project started while two were running");

        service.ReleaseAll();
        var result = await analysis;

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(service.Started, Has.Count.EqualTo(5));
            Assert.That(service.MaxRunning, Is.EqualTo(2));
            Assert.That(result!.DocumentDiagnostics, Has.Count.EqualTo(5));
        });
    }

    [Test]
    public async Task LargestProjectsStartFirst()
    {
        var projects = new CSharpWorkspaceSemanticContexts(
            [CreateProject("Small", 1), CreateProject("Large", 3), CreateProject("Medium", 2)],
            []);
        var service = new ControlledWorkspaceDiagnosticService();
        service.ReleaseAll();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            new FakeSemanticContextProvider(projects),
            service,
            new FakeSyntaxService(),
            maxConcurrentProjects: 1);

        await coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), []);

        Assert.That(service.Started, Is.EqualTo(LargestFirstOrder));
    }

    [Test]
    public async Task ResultMatchesASequentialPassWhateverOrderProjectsFinishIn()
    {
        // Both projects contain Shared.cs; a sequential pass keeps the later project's result for it.
        var sharedPath = Path.GetFullPath("Shared.cs");
        var first = CreateProject("First", 1, sharedPath);
        var second = CreateProject("Second", 0, sharedPath);
        var service = new ControlledWorkspaceDiagnosticService();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            new FakeSemanticContextProvider(new CSharpWorkspaceSemanticContexts([first, second], [])),
            service,
            new FakeSyntaxService(),
            maxConcurrentProjects: 2);

        var analysis = coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), []);
        await service.WaitForStartedAsync(2);
        service.Release("Second");
        await service.WaitForFinishedAsync("Second");
        service.Release("First");
        var result = await analysis;

        Assert.That(
            result!.DocumentDiagnostics.Single(item => item.FilePath == sharedPath).Diagnostics.Single().Id,
            Is.EqualTo("Second"));
    }

    [Test]
    public async Task EachProjectIsReportedAsSoonAsItFinishes()
    {
        var projects = CreateProjects("Quick", "Slow");
        var service = new ControlledWorkspaceDiagnosticService();
        var reports = new RecordingProgress();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            new FakeSemanticContextProvider(projects),
            service,
            new FakeSyntaxService(),
            maxConcurrentProjects: 2);

        var analysis = coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), [], reports);
        await service.WaitForStartedAsync(2);
        service.Release("Quick");
        await reports.WaitForCountAsync(1);

        Assert.Multiple(() =>
        {
            Assert.That(analysis.IsCompleted, Is.False);
            Assert.That(reports.Reports.Single().Single().Diagnostics.Single().Id, Is.EqualTo("Quick"));
        });

        service.Release("Slow");
        var result = await analysis;

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(reports.Reports, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task CancellingStopsProjectsThatHaveNotStarted()
    {
        var projects = CreateProjects("A", "B", "C");
        var service = new ControlledWorkspaceDiagnosticService();
        var reports = new RecordingProgress();
        using var cancellation = new CancellationTokenSource();
        using var coordinator = new WorkspaceDiagnosticsCoordinator(
            new FakeSemanticContextProvider(projects),
            service,
            new FakeSyntaxService(),
            maxConcurrentProjects: 1);

        var analysis = coordinator.AnalyzeLatestAsync(Path.GetFullPath("workspace"), [], reports, cancellation.Token);
        await service.WaitForStartedAsync(1);
        await cancellation.CancelAsync();
        service.ReleaseAll();
        var result = await analysis;

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Null);
            Assert.That(service.Started, Has.Count.EqualTo(1));
            Assert.That(reports.Reports, Is.Empty);
        });
    }

    private static readonly string[] LargestFirstOrder = ["Large", "Medium", "Small"];

    private static CSharpWorkspaceSemanticContexts CreateProjects(params string[] names) =>
        new(names.Select(name => CreateProject(name, 1)).ToArray(), []);

    /// <summary>A project named by its first document, with <paramref name="documentCount"/> own documents and optional shared ones.</summary>
    private static CSharpWorkspaceProjectContext CreateProject(string name, int documentCount, params string[] sharedPaths)
    {
        var identity = Path.GetFullPath(Path.Combine(name, name + ".cs"));
        var paths = Enumerable.Range(0, documentCount)
            .Select(index => index == 0 ? identity : Path.GetFullPath(Path.Combine(name, $"File{index}.cs")))
            .Concat(sharedPaths)
            .ToArray();
        var documents = paths.Select(static path => new CSharpSourceDocument(path, "class C { }")).ToArray();
        return new CSharpWorkspaceProjectContext(new CSharpSemanticContext(identity, documents), paths);
    }

    /// <summary>Holds every project's analysis until the test releases it, and records the order they ran in.</summary>
    private sealed class ControlledWorkspaceDiagnosticService : ICSharpWorkspaceDiagnosticService
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, TaskCompletionSource> _releases = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TaskCompletionSource> _finished = new(StringComparer.Ordinal);
        private readonly List<string> _started = [];
        private bool _releaseAll;
        private int _running;

        public IReadOnlyList<string> Started
        {
            get
            {
                lock (_gate)
                {
                    return _started.ToArray();
                }
            }
        }

        public int MaxRunning { get; private set; }

        public async Task<IReadOnlyList<CSharpDocumentDiagnostics>> AnalyzeDocumentsAsync(
            CSharpSemanticContext context,
            IReadOnlyList<string> documentPaths,
            CancellationToken cancellationToken = default)
        {
            var name = Path.GetFileNameWithoutExtension(context.ActiveDocumentPath)!;
            TaskCompletionSource release;
            lock (_gate)
            {
                _started.Add(name);
                _running++;
                MaxRunning = Math.Max(MaxRunning, _running);
                release = GetOrAdd(_releases, name);
                if (_releaseAll)
                {
                    release.TrySetResult();
                }
            }

            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            lock (_gate)
            {
                _running--;
                GetOrAdd(_finished, name).TrySetResult();
            }

            return documentPaths
                .Select(path => new CSharpDocumentDiagnostics(
                    path,
                    [new CSharpDiagnostic(name, name, CSharpDiagnosticSeverity.Error, 1, 1, 1, 2)]))
                .ToArray();
        }

        public void Release(string name)
        {
            lock (_gate)
            {
                GetOrAdd(_releases, name).TrySetResult();
            }
        }

        public void ReleaseAll()
        {
            lock (_gate)
            {
                _releaseAll = true;
                foreach (var release in _releases.Values)
                {
                    release.TrySetResult();
                }
            }
        }

        public async Task WaitForStartedAsync(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Started.Count < count)
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), $"{count} projects did not start");
                await Task.Delay(10);
            }
        }

        public Task WaitForFinishedAsync(string name)
        {
            lock (_gate)
            {
                return GetOrAdd(_finished, name).Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        private static TaskCompletionSource GetOrAdd(Dictionary<string, TaskCompletionSource> sources, string name)
        {
            if (!sources.TryGetValue(name, out var source))
            {
                source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                sources.Add(name, source);
            }

            return source;
        }
    }

    /// <summary>Records reports on the reporting thread, unlike <see cref="Progress{T}"/>, which posts them.</summary>
    private sealed class RecordingProgress : IProgress<IReadOnlyList<CSharpDocumentDiagnostics>>
    {
        private readonly List<IReadOnlyList<CSharpDocumentDiagnostics>> _reports = [];

        public IReadOnlyList<IReadOnlyList<CSharpDocumentDiagnostics>> Reports
        {
            get
            {
                lock (_reports)
                {
                    return _reports.ToArray();
                }
            }
        }

        public void Report(IReadOnlyList<CSharpDocumentDiagnostics> value)
        {
            lock (_reports)
            {
                _reports.Add(value);
            }
        }

        public async Task WaitForCountAsync(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Reports.Count < count)
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), $"{count} reports did not arrive");
                await Task.Delay(10);
            }
        }
    }

    private sealed class FakeSemanticContextProvider(CSharpWorkspaceSemanticContexts contexts)
        : ICSharpSemanticContextProvider
    {
        public Task<CSharpSemanticContext?> CreateAsync(
            string workspacePath,
            CSharpSourceDocument activeDocument,
            IReadOnlyList<CSharpSourceDocument> openDocuments,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CSharpSemanticContext?> CreateWorkspaceAsync(
            string workspacePath,
            IReadOnlyList<CSharpSourceDocument> openDocuments,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CSharpWorkspaceSemanticContexts?> CreateWorkspaceProjectContextsAsync(
            string workspacePath,
            IReadOnlyList<CSharpSourceDocument> openDocuments,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<CSharpWorkspaceSemanticContexts?>(contexts);
        }
    }

    private sealed class FakeWorkspaceDiagnosticService(string diagnosticPath)
        : ICSharpWorkspaceDiagnosticService
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<CSharpDocumentDiagnostics>> AnalyzeDocumentsAsync(
            CSharpSemanticContext context,
            IReadOnlyList<string> documentPaths,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            IReadOnlyList<CSharpDocumentDiagnostics> result = documentPaths
                .Select(path => new CSharpDocumentDiagnostics(
                    path,
                    path == diagnosticPath
                        ? [new CSharpDiagnostic(
                            "CS0103",
                            "The name does not exist in the current context",
                            CSharpDiagnosticSeverity.Error,
                            1,
                            1,
                            1,
                            4)]
                        : []))
                .ToArray();
            return Task.FromResult(result);
        }
    }

    private sealed class FakeSyntaxService : ICSharpSyntaxService
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<CSharpDiagnostic>> AnalyzeAsync(
            string sourceText,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult<IReadOnlyList<CSharpDiagnostic>>(
                [new CSharpDiagnostic(
                    "CS1002",
                    "; expected",
                    CSharpDiagnosticSeverity.Error,
                    1,
                    1,
                    1,
                    1)]);
        }
    }
}
