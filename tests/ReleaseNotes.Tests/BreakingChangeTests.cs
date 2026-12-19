namespace Broadside.Tools.ReleaseNotes.Tests;

/// <summary>Breaking changes (<c>!</c> after the type, a <c>BREAKING CHANGE:</c> footer, removed public API) are called out first.</summary>
public sealed class BreakingChangeTests
{
    [Fact]
    public void A_bang_after_the_type_is_a_breaking_change()
    {
        using var repo = new TempRepository();
        repo.Tag("v0.1.0").Commit("feat(cos)!: rename CosName.Value to CosName.Text");

        string notes = ReleaseNotesGenerator.Generate(repo.Root, new ReleaseNotesOptions()).Markdown;

        Assert.StartsWith("### Breaking changes\n\n- **cos:** rename CosName.Value to CosName.Text\n", notes[notes.IndexOf("### ", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void A_breaking_change_footer_gives_the_breaking_note()
    {
        using var repo = new TempRepository();
        repo.Tag("v0.1.0").Commit("refactor(text): split extraction options\n\nBREAKING CHANGE: TextOptions.Layout moved to TextLayoutOptions.");

        ReleaseNoteEntry entry = Assert.Single(ReleaseNotesGenerator.Generate(repo.Root, new ReleaseNotesOptions()).Entries);

        Assert.Equal("TextOptions.Layout moved to TextLayoutOptions.", entry.BreakingNote);
    }

    [Fact]
    public void A_breaking_commit_inside_a_merged_pull_request_makes_the_pull_request_breaking()
    {
        using var repo = new TempRepository();
        repo.Tag("v0.1.0")
            .Checkout("50-api", create: true)
            .Commit("refactor(api)!: drop PdfDocument.Load")
            .Checkout("main")
            .Merge("50-api", "Merge pull request #51 from owner/50-api\n\nrefactor(api): tidy the document API (#50)");

        string notes = ReleaseNotesGenerator.Generate(repo.Root, new ReleaseNotesOptions()).Markdown;

        Assert.Contains("### Breaking changes\n\n- **api:** drop PdfDocument.Load\n", notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Public_api_entries_added_and_removed_since_the_last_tag_are_listed_per_package()
    {
        using var repo = new TempRepository();
        repo.CommitFile("src/Broadside/PublicAPI.Shipped.txt", "#nullable enable\nBroadside.PdfDocument\nBroadside.PdfDocument.Load() -> void\n", "build: ship the API")
            .CommitFile("src/Broadside/PublicAPI.Unshipped.txt", "#nullable enable\n", "build: start unshipped")
            .Tag("v0.1.0")
            .CommitFile("src/Broadside/PublicAPI.Unshipped.txt", "#nullable enable\n*REMOVED*Broadside.PdfDocument.Load() -> void\nBroadside.PdfDocument.Open() -> void\n", "feat(api): open instead of load");

        ReleaseNotesResult result = ReleaseNotesGenerator.Generate(repo.Root, new ReleaseNotesOptions());

        PackageApiChange change = Assert.Single(result.ApiChanges);
        Assert.Equal("Broadside", change.Package);
        Assert.Equal(["Broadside.PdfDocument.Open() -> void"], change.Added);
        Assert.Equal(["Broadside.PdfDocument.Load() -> void"], change.Removed);
        Assert.Contains("| `Broadside` | 1 | 1 |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("- Public API removed or changed in `Broadside`", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("([diff](https://github.com/michaelstonis/Broadside/compare/v0.1.0...", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Members_the_compiler_generates_are_left_out_of_the_public_api_diff()
    {
        // Before: what PublicApiAnalyzers 3.3.4 listed. After: what 5.x lists for the same types (#1004), plus one real addition to each.
        const string before = """
            #nullable enable
            Broadside.Cell
            Broadside.Cell.Cell(int Row, string! Text) -> void
            Broadside.Cell.Row.get -> int
            Broadside.Cell.Row.init -> void
            Broadside.Cell.Text.get -> string!
            Broadside.Cell.Text.init -> void
            Broadside.Span
            Broadside.Span.Span() -> void
            Broadside.Span.Span(int Start, int Length = 0) -> void
            Broadside.Span.Start.get -> int
            Broadside.Span.Length.get -> int
            Broadside.Note
            Broadside.Note.Note() -> void
            Broadside.PageExtensions
            Broadside.PageExtensions.extension(Broadside.PdfPage!)
            Broadside.PageExtensions.extension(Broadside.PdfPage!).SaveSvg(string! path) -> void
            Broadside.PageExtensions.extension(Broadside.PdfPage!).Area.get -> double

            """;
        const string after = before + """
            Broadside.Cell.<Clone>$() -> Broadside.Cell!
            Broadside.Cell.Deconstruct(out int Row, out string! Text) -> void
            Broadside.Cell.Equals(Broadside.Cell? other) -> bool
            override Broadside.Cell.Equals(object? obj) -> bool
            override Broadside.Cell.GetHashCode() -> int
            override Broadside.Cell.ToString() -> string!
            static Broadside.Cell.operator !=(Broadside.Cell? left, Broadside.Cell? right) -> bool
            static Broadside.Cell.operator ==(Broadside.Cell? left, Broadside.Cell? right) -> bool
            Broadside.Cell.Deconstruct(out int Row) -> void
            Broadside.Span.Deconstruct(out int Start, out int Length) -> void
            Broadside.Span.Equals(Broadside.Span other) -> bool
            ~override Broadside.Span.Equals(object obj) -> bool
            override Broadside.Span.GetHashCode() -> int
            ~override Broadside.Span.ToString() -> string
            static Broadside.Span.operator !=(Broadside.Span left, Broadside.Span right) -> bool
            static Broadside.Span.operator ==(Broadside.Span left, Broadside.Span right) -> bool
            override Broadside.Note.ToString() -> string!
            static Broadside.PageExtensions.SaveSvg(this Broadside.PdfPage! page, string! path) -> void
            static Broadside.PageExtensions.get_Area(Broadside.PdfPage! page) -> double
            static Broadside.PageExtensions.Render(Broadside.PdfPage! page) -> void

            """;
        using var repo = new TempRepository();
        repo.CommitFile("src/Broadside/PublicAPI.Shipped.txt", before, "build: ship the API")
            .Tag("v0.1.0")
            .CommitFile("src/Broadside/PublicAPI.Shipped.txt", after, "build(deps): take PublicApiAnalyzers 5.6.0");

        PackageApiChange change = Assert.Single(ReleaseNotesGenerator.Generate(repo.Root, new ReleaseNotesOptions()).ApiChanges);

        // A Deconstruct no primary constructor generates, an override on a class that is not a record, and a static method that no
        // extension block member lowers to are the author's.
        Assert.Equal(
            [
                "Broadside.Cell.Deconstruct(out int Row) -> void",
                "override Broadside.Note.ToString() -> string!",
                "static Broadside.PageExtensions.Render(Broadside.PdfPage! page) -> void",
            ],
            change.Added);
        Assert.Empty(change.Removed);
    }
}
