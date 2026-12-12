using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Toren.App.Diagnostics.Contracts;
using Toren.App.Diagnostics.ViewModels;
using Toren.App.Documents.Contracts;
using Toren.App.Documents.Models;
using Toren.App.Layout.Contracts;
using Toren.App.Layout.Models;
using Toren.App.Telemetry.Contracts;
using Toren.App.Telemetry.Models;
using Toren.DotNet.Environment.Contracts;
using Toren.DotNet.Environment.Models;
using Toren.Language.CSharp.Models;
using Toren.Workspaces.Contracts;
using Toren.Workspaces.Models;

namespace Toren.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IDotNetEnvironmentService _dotNetEnvironmentService;
    private readonly IDotNetSdkResolver _dotNetSdkResolver;
    private readonly IWorkspaceClassifier _workspaceClassifier;
    private readonly IRecentWorkspaceStore _recentWorkspaceStore;
    private readonly IDocumentSessionStore _documentSessionStore;
    private readonly IDocumentDiagnosticsCoordinator _documentDiagnosticsCoordinator;
    private readonly IWorkspaceDiagnosticsCoordinator? _workspaceDiagnosticsCoordinator;
    private int _workspaceDiagnosticsGeneration;
    private readonly IPerformanceTelemetry? _performanceTelemetry;
    private readonly IWorkspaceLayoutStore? _workspaceLayoutStore;
    private readonly string _platformSummary = RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macOS"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "Linux"
        : RuntimeInformation.OSDescription;
    private bool _disposed;
    private string? _layoutWorkspacePath;
    private CancellationTokenSource? _revealCancellation;

    [ObservableProperty]
    private string _workspaceTitle = "No workspace open";

    [ObservableProperty]
    private string _workspacePath = "Open a folder, .sln, .slnx, or .csproj file to begin.";

    [ObservableProperty]
    private string _sdkSummary = ".NET SDK: detecting...";

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeClosed))]
    [NotifyPropertyChangedFor(nameof(IsWelcomeContentVisible))]
    private bool _isWelcomeOpen = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeContentVisible))]
    private bool _isWelcomeSelected = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecentEmpty))]
    private bool _hasRecentWorkspaces;

    public MainWindowViewModel(
        IDotNetEnvironmentService dotNetEnvironmentService,
        IDotNetSdkResolver dotNetSdkResolver,
        IWorkspaceClassifier workspaceClassifier,
        IWorkspaceTreeService workspaceTreeService,
        IRecentWorkspaceStore recentWorkspaceStore,
        IDocumentSessionStore documentSessionStore,
        IDocumentDiagnosticsCoordinator documentDiagnosticsCoordinator,
        DocumentHostViewModel documents,
        IWorkspaceDiagnosticsCoordinator? workspaceDiagnosticsCoordinator = null,
        Func<Task>? yieldToUserInterface = null,
        IWorkspaceLayoutStore? workspaceLayoutStore = null,
        IPerformanceTelemetry? performanceTelemetry = null)
    {
        _performanceTelemetry = performanceTelemetry;
        _dotNetEnvironmentService = dotNetEnvironmentService ?? throw new ArgumentNullException(nameof(dotNetEnvironmentService));
        _dotNetSdkResolver = dotNetSdkResolver ?? throw new ArgumentNullException(nameof(dotNetSdkResolver));
        _workspaceClassifier = workspaceClassifier ?? throw new ArgumentNullException(nameof(workspaceClassifier));
        _recentWorkspaceStore = recentWorkspaceStore ?? throw new ArgumentNullException(nameof(recentWorkspaceStore));
        _documentSessionStore = documentSessionStore ?? throw new ArgumentNullException(nameof(documentSessionStore));
        _documentDiagnosticsCoordinator = documentDiagnosticsCoordinator
            ?? throw new ArgumentNullException(nameof(documentDiagnosticsCoordinator));
        _workspaceDiagnosticsCoordinator = workspaceDiagnosticsCoordinator;
        _workspaceLayoutStore = workspaceLayoutStore;
        Documents = documents ?? throw new ArgumentNullException(nameof(documents));
        Explorer = new ExplorerViewModel(workspaceTreeService, yieldToUserInterface);
        Problems = new ProblemsViewModel();
        Documents.PropertyChanged += Documents_OnPropertyChanged;
        Explorer.PropertyChanged += Explorer_OnPropertyChanged;
    }

    public ObservableCollection<DotNetSdkInfo> InstalledSdks { get; } = new();

    public ObservableCollection<WorkspaceDescriptor> RecentWorkspaces { get; } = new();

    public ExplorerViewModel Explorer { get; }

    public DocumentHostViewModel Documents { get; }

    public ProblemsViewModel Problems { get; }

    /// <summary>Set by the window so panel sizes can be saved and restored with the layout.</summary>
    public IPanelLayoutHost? PanelHost { get; set; }

    public bool IsWelcomeClosed => !IsWelcomeOpen;

    public bool IsWelcomeContentVisible => IsWelcomeOpen && IsWelcomeSelected;

    public bool IsRecentEmpty => !HasRecentWorkspaces;

    public string PlatformSummary => _platformSummary;

    public void CloseWelcome()
    {
        IsWelcomeOpen = false;
        IsWelcomeSelected = false;
        if (Documents.ActiveDocument is null && Documents.OpenDocuments.Count > 0)
        {
            Documents.Activate(Documents.OpenDocuments[^1]);
        }
    }

    public void ActivateWelcome()
    {
        if (!IsWelcomeOpen)
        {
            return;
        }

        Documents.Deactivate();
        _documentDiagnosticsCoordinator.CancelPending();
        IsWelcomeSelected = true;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var sdkResult = await _dotNetEnvironmentService
            .GetInstalledSdksAsync(cancellationToken)
            .ConfigureAwait(true);

        if (!sdkResult.IsSuccess)
        {
            SdkSummary = ".NET SDK: unavailable";
            StatusText = sdkResult.Error.Message;
        }
        else
        {
            InstalledSdks.Clear();
            foreach (var sdk in sdkResult.Value)
            {
                InstalledSdks.Add(sdk);
            }

            SdkSummary = sdkResult.Value.Count == 0
                ? ".NET SDK: not found"
                : $".NET SDK: {sdkResult.Value[^1].Version}";
        }

        var recent = await _recentWorkspaceStore.LoadAsync(cancellationToken).ConfigureAwait(true);
        if (recent.IsSuccess)
        {
            SetRecentWorkspaces(recent.Value);
            foreach (var workspace in recent.Value)
            {
                var opening = Stopwatch.StartNew();
                if (ActivateWorkspace(workspace, closeWelcome: false))
                {
                    StatusText = $"Restored {workspace.DisplayName}";
                    await ExpandRootAsync(cancellationToken).ConfigureAwait(true);
                    _performanceTelemetry?.Record(PerformanceMetrics.WorkspaceOpen, opening.Elapsed);
                    await RefreshWorkspaceSdkAsync(workspace, cancellationToken).ConfigureAwait(true);
                    break;
                }
            }
        }
        else
        {
            StatusText = recent.Error.Message;
        }

        await RestoreDocumentSessionAsync(cancellationToken).ConfigureAwait(true);
        await LoadWorkspaceLayoutAsync(cancellationToken).ConfigureAwait(true);
        await RefreshWorkspaceDiagnosticsAsync(cancellationToken).ConfigureAwait(true);
        await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
    }

    public async Task OpenDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        await OpenWorkspaceAsync(_workspaceClassifier.ClassifyDirectory(path), cancellationToken).ConfigureAwait(true);
    }

    public async Task OpenWorkspaceFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!_workspaceClassifier.TryClassifyFile(path, out var descriptor) || descriptor is null)
        {
            StatusText = "The selected file is not a supported .NET workspace.";
            return;
        }

        await OpenWorkspaceAsync(descriptor, cancellationToken).ConfigureAwait(true);
    }

    public async Task OpenRecentAsync(WorkspaceDescriptor workspace, CancellationToken cancellationToken = default)
    {
        await OpenWorkspaceAsync(workspace, cancellationToken).ConfigureAwait(true);
    }

    public void SetStatus(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        StatusText = message;
    }

    public async Task ExpandNodeAsync(WorkspaceNodeViewModel node, CancellationToken cancellationToken = default)
    {
        var result = await Explorer.ExpandAsync(node, cancellationToken).ConfigureAwait(true);
        if (result.IsFailure)
        {
            StatusText = result.Error.Message;
        }
    }

    /// <param name="preview">
    /// Opens the file in the reusable preview tab (single click in Explorer); false opens a regular tab.
    /// </param>
    public async Task OpenDocumentAsync(
        WorkspaceNodeViewModel node,
        CancellationToken cancellationToken = default,
        bool preview = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsPlaceholder
            || node.Node.Kind is not WorkspaceNodeKind.File and not WorkspaceNodeKind.SymbolicLink)
        {
            return;
        }

        var opened = await Documents.OpenAsync(node.Node.Path, cancellationToken, preview).ConfigureAwait(true);
        if (!opened.IsSuccess)
        {
            StatusText = opened.Error.Message;
            return;
        }

        IsWelcomeSelected = false;
        await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
        StatusText = $"Opened {opened.Value.Title}";
    }

    public async Task ActivateDocumentAsync(
        OpenDocumentViewModel document,
        CancellationToken cancellationToken = default)
    {
        Documents.Activate(document);
        IsWelcomeSelected = false;
        await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
    }

    public async Task CloseDocumentAsync(
        OpenDocumentViewModel document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Documents.TryClose(document))
        {
            StatusText = document.IsDirty
                ? $"Save changes to {document.Title} before closing it."
                : document.IsPinned
                    ? $"Unpin {document.Title} before closing it."
                    : $"Could not close {document.Title}.";
            return;
        }

        StatusText = $"Closed {document.Title}";
        if (Documents.ActiveDocument is null)
        {
            _documentDiagnosticsCoordinator.CancelPending();
            if (IsWelcomeOpen)
            {
                IsWelcomeSelected = true;
            }

            return;
        }

        await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
    }

    public async Task SaveActiveDocumentAsync(CancellationToken cancellationToken = default)
    {
        var saved = await Documents.SaveActiveAsync(cancellationToken).ConfigureAwait(true);
        if (saved.IsSuccess)
        {
            await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
            StatusText = $"Saved {saved.Value.Title}";
        }
        else
        {
            StatusText = saved.Error.Message;
        }
    }

    public async Task RefreshWorkspaceDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        if (_workspaceDiagnosticsCoordinator is null || !Explorer.IsWorkspaceOpen)
        {
            return;
        }

        var workspacePath = WorkspacePath;
        var openDocuments = Documents.OpenDocuments
            .Where(document => Path.GetExtension(document.Path).Equals(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(document => new CSharpSourceDocument(document.Path, document.Text))
            .ToArray();
        // Each finished project is shown right away. Reports are posted to the UI thread, so one
        // can arrive after a newer pass started or after this pass completed; the generation
        // discards those.
        var generation = ++_workspaceDiagnosticsGeneration;
        var analysis = Stopwatch.StartNew();
        var firstProjectShown = false;
        var projectCompleted = new Progress<IReadOnlyList<CSharpDocumentDiagnostics>>(partial =>
        {
            if (generation == _workspaceDiagnosticsGeneration
                && Explorer.IsWorkspaceOpen
                && WorkspacePath.Equals(workspacePath, StringComparison.Ordinal))
            {
                Problems.MergeWorkspaceFiles(partial);
                if (!firstProjectShown)
                {
                    firstProjectShown = true;
                    _performanceTelemetry?.Record(PerformanceMetrics.ProblemsFirstProject, analysis.Elapsed);
                }
            }
        });
        var diagnostics = await _workspaceDiagnosticsCoordinator
            .AnalyzeLatestAsync(workspacePath, openDocuments, projectCompleted, cancellationToken)
            .ConfigureAwait(true);
        if (diagnostics is null
            || generation != _workspaceDiagnosticsGeneration
            || !Explorer.IsWorkspaceOpen
            || !WorkspacePath.Equals(workspacePath, StringComparison.Ordinal))
        {
            return;
        }

        _workspaceDiagnosticsGeneration++;
        Problems.ReplaceWorkspace(diagnostics);
        _performanceTelemetry?.Record(PerformanceMetrics.ProblemsComplete, analysis.Elapsed);
    }

    public async Task RefreshActiveDiagnosticsAsync(
        bool debounce,
        CancellationToken cancellationToken = default)
    {
        var document = Documents.ActiveDocument;
        if (document is null)
        {
            _documentDiagnosticsCoordinator.CancelPending();
            return;
        }

        var analyzedText = document.Text;
        var diagnostics = await _documentDiagnosticsCoordinator
            .AnalyzeLatestAsync(document.Path, analyzedText, debounce, cancellationToken)
            .ConfigureAwait(true);
        if (diagnostics is null
            || !ReferenceEquals(Documents.ActiveDocument, document)
            || !document.Text.Equals(analyzedText, StringComparison.Ordinal))
        {
            return;
        }

        Problems.ReplaceFile(document.Path, diagnostics);
    }

    public async Task<bool> PersistDocumentSessionAsync(CancellationToken cancellationToken = default)
    {
        await SaveWorkspaceLayoutAsync(cancellationToken).ConfigureAwait(true);
        var saved = await _documentSessionStore
            .SaveAsync(Documents.CaptureSession(), cancellationToken)
            .ConfigureAwait(true);
        if (!saved.IsSuccess)
        {
            StatusText = saved.Error.Message;
        }

        return saved.IsSuccess;
    }

    /// <summary>Opens the second editor (or closes it when it already has this orientation).</summary>
    public void ToggleSplit(EditorSplitOrientation orientation) =>
        Documents.SetSplit(Documents.SplitOrientation == orientation ? EditorSplitOrientation.None : orientation);

    public async Task FocusEditorPaneAsync(bool secondary, CancellationToken cancellationToken = default)
    {
        var before = Documents.ActiveDocument;
        Documents.FocusPane(secondary);
        if (!ReferenceEquals(before, Documents.ActiveDocument))
        {
            await RefreshActiveDiagnosticsAsync(debounce: false, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Selects a file or folder in the Explorer, expanding the tree as needed.</summary>
    public async Task RevealInExplorerAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!await Explorer.RevealAsync(path, cancellationToken).ConfigureAwait(true))
        {
            StatusText = "That item is not part of the Explorer tree.";
        }
    }

    public async Task SaveWorkspaceLayoutAsync(CancellationToken cancellationToken = default)
    {
        if (_workspaceLayoutStore is null || _layoutWorkspacePath is null)
        {
            return;
        }

        var panels = PanelHost?.CapturePanelLayout() ?? new PanelLayout(null, null, null);
        var layout = new WorkspaceLayoutState(
            panels.SidebarWidth,
            panels.ToolPanelHeight,
            Documents.SplitOrientation,
            panels.SplitRatio,
            Documents.SecondaryDocument?.Path,
            Documents.OpenDocuments.Where(document => document.IsPinned).Select(document => document.Path).ToArray(),
            Explorer.SyncWithActiveDocument);

        var saved = await _workspaceLayoutStore
            .SaveAsync(_layoutWorkspacePath, layout, cancellationToken)
            .ConfigureAwait(true);
        if (!saved.IsSuccess)
        {
            StatusText = saved.Error.Message;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _revealCancellation?.Cancel();
        _revealCancellation?.Dispose();
        _documentDiagnosticsCoordinator.Dispose();
        _workspaceDiagnosticsCoordinator?.Dispose();
    }

    private async Task<bool> OpenWorkspaceAsync(WorkspaceDescriptor workspace, CancellationToken cancellationToken)
    {
        await SaveWorkspaceLayoutAsync(cancellationToken).ConfigureAwait(true);
        var opening = Stopwatch.StartNew();
        if (!ActivateWorkspace(workspace, closeWelcome: true))
        {
            return false;
        }

        await ExpandRootAsync(cancellationToken).ConfigureAwait(true);
        _performanceTelemetry?.Record(PerformanceMetrics.WorkspaceOpen, opening.Elapsed);
        await LoadWorkspaceLayoutAsync(cancellationToken).ConfigureAwait(true);
        await RefreshWorkspaceSdkAsync(workspace, cancellationToken).ConfigureAwait(true);
        await RefreshWorkspaceDiagnosticsAsync(cancellationToken).ConfigureAwait(true);

        var recorded = await _recentWorkspaceStore.RecordAsync(workspace, cancellationToken).ConfigureAwait(true);
        if (recorded.IsSuccess)
        {
            SetRecentWorkspaces(recorded.Value);
        }
        else
        {
            StatusText = recorded.Error.Message;
        }

        return true;
    }

    private bool ActivateWorkspace(WorkspaceDescriptor workspace, bool closeWelcome)
    {
        _documentDiagnosticsCoordinator.CancelPending();
        _workspaceDiagnosticsCoordinator?.CancelPending();
        var result = Explorer.Open(workspace);
        if (!result.IsSuccess)
        {
            StatusText = result.Error.Message;
            return false;
        }

        Problems.Clear();
        WorkspaceTitle = workspace.DisplayName;
        WorkspacePath = workspace.Path;
        Documents.WorkspaceRoot = GetWorkspaceDirectory(workspace);
        if (closeWelcome)
        {
            IsWelcomeOpen = false;
            IsWelcomeSelected = false;
        }
        StatusText = $"Opened {workspace.Kind}: {workspace.Path}";
        return true;
    }

    private async Task RefreshWorkspaceSdkAsync(
        WorkspaceDescriptor workspace,
        CancellationToken cancellationToken)
    {
        var resolved = await _dotNetSdkResolver
            .ResolveVersionAsync(GetWorkspaceDirectory(workspace), cancellationToken)
            .ConfigureAwait(true);
        if (resolved.IsSuccess)
        {
            SdkSummary = $".NET SDK: {resolved.Value}";
        }
        else
        {
            SdkSummary = ".NET SDK: unresolved";
            StatusText = resolved.Error.Message;
        }
    }

    private async Task RestoreDocumentSessionAsync(CancellationToken cancellationToken)
    {
        var session = await _documentSessionStore.LoadAsync(cancellationToken).ConfigureAwait(true);
        if (!session.IsSuccess)
        {
            StatusText = session.Error.Message;
            return;
        }

        var restoredCount = await Documents
            .RestoreSessionAsync(session.Value, cancellationToken)
            .ConfigureAwait(true);
        if (restoredCount > 0)
        {
            IsWelcomeSelected = false;
            StatusText = $"Restored {restoredCount} document tab{(restoredCount == 1 ? string.Empty : "s")}.";
        }
    }

    private static string GetWorkspaceDirectory(WorkspaceDescriptor workspace)
    {
        var fullPath = Path.GetFullPath(workspace.Path);
        return workspace.Kind == WorkspaceKind.Folder
            ? fullPath
            : Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
    }

    private void SetRecentWorkspaces(IReadOnlyList<WorkspaceDescriptor> workspaces)
    {
        RecentWorkspaces.Clear();
        foreach (var workspace in workspaces)
        {
            RecentWorkspaces.Add(workspace);
        }

        HasRecentWorkspaces = RecentWorkspaces.Count > 0;
    }

    private async Task LoadWorkspaceLayoutAsync(CancellationToken cancellationToken)
    {
        if (_workspaceLayoutStore is null || !Explorer.IsWorkspaceOpen)
        {
            return;
        }

        _layoutWorkspacePath = WorkspacePath;
        var loaded = await _workspaceLayoutStore
            .LoadAsync(WorkspacePath, cancellationToken)
            .ConfigureAwait(true);
        if (!loaded.IsSuccess)
        {
            StatusText = loaded.Error.Message;
            return;
        }

        var layout = loaded.Value!;
        Explorer.SyncWithActiveDocument = layout.SyncWithActiveDocument;
        Documents.ApplyLayout(layout);
        PanelHost?.ApplyPanelLayout(new PanelLayout(layout.SidebarWidth, layout.ToolPanelHeight, layout.SplitRatio));
    }

    private async void Documents_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(DocumentHostViewModel.ActiveDocument))
        {
            await RevealActiveDocumentAsync().ConfigureAwait(true);
        }
    }

    private async void Explorer_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(ExplorerViewModel.SyncWithActiveDocument))
        {
            await RevealActiveDocumentAsync().ConfigureAwait(true);
        }
    }

    private async Task RevealActiveDocumentAsync()
    {
        if (!Explorer.SyncWithActiveDocument || Documents.ActiveDocument is not { } document)
        {
            return;
        }

        // A newer reveal (for example a quick tab switch) replaces the one still running.
        _revealCancellation?.Cancel();
        _revealCancellation?.Dispose();
        var cancellation = _revealCancellation = new CancellationTokenSource();

        try
        {
            await Explorer.RevealAsync(document.Path, cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer reveal or a workspace switch replaced this one.
        }
    }

    private async Task ExpandRootAsync(CancellationToken cancellationToken)
    {
        var root = Explorer.Roots[0];
        // Start loading before expansion so the routed UI event cannot start a duplicate request.
        var load = ExpandNodeAsync(root, cancellationToken);
        root.IsExpanded = true;
        await load.ConfigureAwait(true);
    }
}
