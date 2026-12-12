using Toren.App.Navigation.Contracts;
using Toren.Language.CSharp.Models;

namespace Toren.App.Navigation.Adapters;

/// <summary>
/// Basic provider: every .cs file under the workspace folder is treated as one project, with
/// open documents (including unsaved edits) taking precedence over the files on disk, and the
/// framework of the running application as references. Good enough for navigating your own
/// code; it does not know about NuGet packages or the separate projects of a solution.
/// </summary>
public sealed class FolderSemanticContextProvider : ICSharpSemanticContextProvider
{
    private const int MaximumFiles = 3000;

    private static readonly string[] ExcludedDirectories = ["bin", "obj", ".git", ".vs", "node_modules"];

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static readonly IReadOnlyList<string> FrameworkReferences = LoadFrameworkReferences();

    public Task<CSharpSemanticContext?> CreateAsync(
        string? workspaceRoot,
        string activeDocumentPath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activeDocumentPath);
        ArgumentNullException.ThrowIfNull(openDocuments);

        return Task.Run(() => Create(workspaceRoot, activeDocumentPath, openDocuments, cancellationToken), cancellationToken);
    }

    private static CSharpSemanticContext? Create(
        string? workspaceRoot,
        string activeDocumentPath,
        IReadOnlyList<CSharpSourceDocument> openDocuments,
        CancellationToken cancellationToken)
    {
        // Open documents first: their text wins over the file on disk.
        var documents = new Dictionary<string, CSharpSourceDocument>(PathComparer);
        foreach (var document in openDocuments)
        {
            documents[document.Path] = document;
        }

        if (!string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot))
        {
            foreach (var path in EnumerateSourceFiles(workspaceRoot, cancellationToken))
            {
                if (documents.Count >= MaximumFiles)
                {
                    break;
                }

                if (documents.ContainsKey(path))
                {
                    continue;
                }

                try
                {
                    documents[path] = new CSharpSourceDocument(path, File.ReadAllText(path));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A file that cannot be read is simply not part of the analysis.
                }
            }
        }

        if (!documents.ContainsKey(activeDocumentPath))
        {
            return null;
        }

        return new CSharpSemanticContext(activeDocumentPath, documents.Values.ToArray())
        {
            // Lets the language service reuse parsed trees between requests.
            ProjectPath = workspaceRoot,
            LanguageVersion = "latest",
            AllowUnsafe = true,
            MetadataReferencePaths = FrameworkReferences,
        };
    }

    private static IEnumerable<string> EnumerateSourceFiles(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            string[] files;
            string[] children;
            try
            {
                files = Directory.GetFiles(directory, "*.cs");
                children = Directory.GetDirectories(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            foreach (var child in children)
            {
                if (!ExcludedDirectories.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(child);
                }
            }
        }
    }

    /// <summary>The framework assemblies of the running application (not Avalonia, Roslyn and the like).</summary>
    private static IReadOnlyList<string> LoadFrameworkReferences()
    {
        var frameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (string.IsNullOrEmpty(frameworkDirectory)
            || AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string platformAssemblies)
        {
            return [];
        }

        return platformAssemblies
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => PathComparer.Equals(Path.GetDirectoryName(path), frameworkDirectory))
            .ToArray();
    }
}
