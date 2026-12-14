namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms shell's framework-free files are the WPF shell's (#676): the same code in another namespace. The WPF shell's are
/// now the shells' shared source (src/Broadside.Viewer/Shells, #851), so until this shell compiles that source too, a fix made there
/// must be made to this shell's copies, and this test says so. Comments may differ (they name the framework).
/// </summary>
public sealed class SharedSourceTests
{
    /// <summary>The copies whose shared file is still the same code; the controller, its host, and the file and data flows changed shape when they were shared.</summary>
    public static TheoryData<string> SharedFiles =>
    [
        "ViewerFrame.cs",
        "TileImageSurface.cs",
        "ReadingOrder.cs",
        "SidebarPanels.Core.cs",
        "ReflowFlow.cs",
    ];

    [Theory]
    [MemberData(nameof(SharedFiles))]
    public void The_copy_is_the_shared_files_code(string file)
    {
        string root = RepositoryRoot();
        string[] shared = Code(Path.Combine(root, "src", "Broadside.Viewer", "Shells", file));
        string[] winForms = Code(Path.Combine(root, "src", "Broadside.Viewer.WinForms", file));
        Assert.Equal(shared, winForms);
    }

    [Fact]
    public void The_view_state_is_the_WPF_shells_code()
    {
        string root = RepositoryRoot();
        string[] wpf = Code(Path.Combine(root, "src", "Broadside.Viewer.Wpf", "PdfViewState.cs"));
        string[] winForms = Code(Path.Combine(root, "src", "Broadside.Viewer.WinForms", "PdfViewState.cs"));
        Assert.Equal(wpf, winForms);
    }

    // The file's code lines: no comments, no blank lines, and neither the namespace nor the side panels' element alias.
    private static string[] Code(string path) =>
    [
        .. File.ReadLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
            .Where(line => !line.StartsWith("namespace Broadside.Viewer", StringComparison.Ordinal))
            .Where(line => !line.StartsWith("using UiElement = ", StringComparison.Ordinal)),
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
