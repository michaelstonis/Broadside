namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms shell compiles the shells' shared source (src/Broadside.Viewer/Shells, #851): its controller, frame, surface,
/// flows and side panels are the WPF shell's, one file each. What is still a copy is the view's public state, which is each shell's
/// own public API in its own namespace: the same code as the WPF shell's (#676), so a change made to one must be made to the other,
/// and this test says so until it is. Comments may differ (they name the framework).
/// </summary>
public sealed class SharedSourceTests
{
    public static TheoryData<string> SharedFiles =>
    [
        "PdfViewState.cs",
    ];

    [Theory]
    [MemberData(nameof(SharedFiles))]
    public void The_shared_file_is_the_WPF_shells_code(string file)
    {
        string root = RepositoryRoot();
        string[] wpf = Code(Path.Combine(root, "src", "Broadside.Viewer.Wpf", file));
        string[] winForms = Code(Path.Combine(root, "src", "Broadside.Viewer.WinForms", file));
        Assert.Equal(wpf, winForms);
    }

    /// <summary>No file of the shared source has a copy in the shell's folder again.</summary>
    [Fact]
    public void No_shared_source_file_is_copied_into_the_shell()
    {
        string root = RepositoryRoot();
        string[] copies =
        [
            .. Directory.EnumerateFiles(Path.Combine(root, "src", "Broadside.Viewer", "Shells"), "*.cs")
                .Select(Path.GetFileName)
                .Where(file => File.Exists(Path.Combine(root, "src", "Broadside.Viewer.WinForms", file!)))
                .Select(file => file!),
        ];
        Assert.Empty(copies);
    }

    // The file's code lines: no comments, no blank lines, and not the namespace.
    private static string[] Code(string path) =>
    [
        .. File.ReadLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
            .Where(line => !line.StartsWith("namespace Broadside.Viewer.", StringComparison.Ordinal)),
    ];

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Broadside.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository root (Broadside.slnx) was not found above " + AppContext.BaseDirectory);
    }
}
