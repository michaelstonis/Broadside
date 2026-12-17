using Broadside.Caching;
using Broadside.Objects;

namespace Broadside;

/// <summary>
/// The linearization information of a file that begins with a linearization parameter dictionary: the dictionary, the objects the
/// first page needs, and the hint tables.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 Annex F, F.3.3 and Table F.1. A linearized file is organized so that its first page can be displayed before the
/// rest of the file has arrived. Reading never relies on linearization: objects are located through the cross-reference
/// sections as in any file. This view exists for consumers that fetch byte ranges progressively.
/// </para>
/// <para>
/// A file keeps its parameter dictionary when an update is appended, but its <c>L</c> entry then no longer matches the file
/// length and the file is no longer linearized (Table F.1, G.7); <see cref="PdfDocument.IsLinearized"/> tells the two apart. The
/// hints may then be stale.
/// </para>
/// <para>The typed properties read <see cref="Dictionary"/> on every call; an entry that is not an integer reads as 0.</para>
/// </remarks>
public sealed class PdfLinearization
{
    private readonly OnceCache<int, PdfLinearizationHints?> _hints = new();
    private readonly OnceCache<int, IReadOnlyList<string>> _structure = new();
    private readonly OnceCache<int, IReadOnlyList<int>> _outdated = new();
    private readonly Func<PdfLinearizationHints?> _readHints;
    private readonly LinearizationChecks? _checks;

    internal PdfLinearization(CosDictionary dictionary, CosReference reference, IReadOnlyList<CosReference> firstPageObjects, Func<PdfLinearizationHints?> readHints, LinearizationChecks? checks = null)
    {
        Dictionary = dictionary;
        Reference = reference;
        FirstPageObjects = firstPageObjects;
        _readHints = readHints;
        _checks = checks;
    }

    /// <summary>Gets the linearization parameter dictionary, the first object in the file.</summary>
    /// <remarks>ISO 32000-2 F.3.3, Table F.1.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the linearization parameter dictionary.</summary>
    /// <remarks>ISO 32000-2 F.3.3: nothing in the document refers to it, but the first-page cross-reference section lists it.</remarks>
    public CosReference Reference { get; }

    /// <summary>Gets the file length the dictionary states (<c>L</c>), in bytes from the <c>%PDF-</c> header.</summary>
    /// <remarks>ISO 32000-2 Table F.1. When it differs from the actual length, the file is not linearized.</remarks>
    public long FileLength => ReadInteger(Names.L);

    /// <summary>Gets the number of pages the dictionary states (<c>N</c>).</summary>
    /// <remarks>ISO 32000-2 Table F.1.</remarks>
    public int PageCount => (int)Math.Clamp(ReadInteger(Names.N), 0, int.MaxValue);

    /// <summary>Gets the object number of the first page's page object (<c>O</c>).</summary>
    /// <remarks>ISO 32000-2 Table F.1.</remarks>
    public int FirstPageObjectNumber => (int)Math.Clamp(ReadInteger(Names.O), 0, int.MaxValue);

    /// <summary>Gets the zero-based page number of the first page (<c>P</c>); 0 when absent.</summary>
    /// <remarks>ISO 32000-2 Table F.1 and F.3.4.</remarks>
    public int FirstPageNumber => (int)Math.Clamp(ReadInteger(Names.P), 0, int.MaxValue);

    /// <summary>
    /// Gets the objects the first-page cross-reference section lists, in object number order: the linearization parameter
    /// dictionary, the catalog and the other document-level objects needed at open, the first page's objects and the primary hint
    /// stream. Empty when the file's original revision has no separate first-page section.
    /// </summary>
    /// <remarks>ISO 32000-2 F.3.4, F.3.5 and F.3.6 (parts 2 to 6 of a linearized file).</remarks>
    public IReadOnlyList<CosReference> FirstPageObjects { get; }

    /// <summary>
    /// Gets the page offset and shared object hint tables, read on first use (hint streams are decoded through the document's
    /// filters); <see langword="null"/> when the hint streams cannot be decoded or read (a diagnostic says why).
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 F.3.6 and F.4.1 to F.4.7. Once the cross-reference sections are all read (always for a local file; for a remote
    /// linearized file, once something needed the main section), reading the hints also runs <see cref="StructureProblems"/> and
    /// <see cref="OutdatedObjects"/>, whose diagnostics then join the document's.
    /// </remarks>
    public PdfLinearizationHints? Hints
    {
        get
        {
            PdfLinearizationHints? hints = ReadHints();
            if (_checks is { CanCheck: var canCheck } && canCheck())
            {
                _ = StructureProblems;
                _ = OutdatedObjects;
            }

            return hints;
        }
    }

    /// <summary>
    /// Gets what does not hold in the file's linearized structure: the numbering and order of its parts against its first-page and
    /// main cross-reference sections, and where its hint tables place the first page, the other pages and the shared object groups.
    /// Empty when everything holds. Each problem is also a <c>LinearizationStructureInvalid</c> information diagnostic, since nothing
    /// read depends on it. The check reads no object: only the cross-reference sections and the hints, and the main section is read
    /// for it if it was not yet.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 F.3 (F.3.1 numbering, F.3.4 first-page section, F.3.6 hint stream number, F.3.7 and F.3.8 page order, F.3.9 shared
    /// objects, F.3.11 main section, Table F.1 <c>E</c> and <c>T</c>). A problem never changes how the file is read: objects are found
    /// through the cross-reference sections, and the hints only where their objects' headers are found in the ranges they give.
    /// </remarks>
    public IReadOnlyList<string> StructureProblems => _checks is null
        ? []
        : _structure.GetOrCreate(0, this, static (_, self) => new Created<IReadOnlyList<string>>(self._checks!.CheckStructure(self)), static (_, _) => []);

    /// <summary>
    /// Gets the objects an update appended to the linearized file redefines that its first-page section or hint tables describe, in
    /// number order; empty when the file has no update or the update leaves them alone, so the hints still describe the file. When
    /// not empty, a <c>LinearizationHintsOutdated</c> information diagnostic lists them.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 Annex G.7: a file longer than <c>L</c> has had an update appended; its hints stay valid only for the objects the
    /// update leaves alone. The updated objects are read through the update's cross-reference section, as in any file.
    /// </remarks>
    public IReadOnlyList<int> OutdatedObjects => _checks is null
        ? []
        : _outdated.GetOrCreate(0, this, static (_, self) => new Created<IReadOnlyList<int>>(self._checks!.FindOutdated(self)), static (_, _) => []);

    /// <summary>The hint tables, read once, without running the checks (which read them themselves).</summary>
    internal PdfLinearizationHints? ReadHints() => _hints.GetOrCreate(
        0,
        _readHints,
        static (_, read) => new Created<PdfLinearizationHints?>(read()),
        static (_, _) => null);

    private long ReadInteger(CosName key) => Dictionary.TryGetValue(key, out CosObject? value) && value is CosInteger integer ? integer.Value : 0;

    /// <summary>How the structure and update checks run: they need the document's cross-reference information and diagnostics.</summary>
    /// <param name="CanCheck">Whether the cross-reference sections are all read, so that reading the hints may run the checks.</param>
    /// <param name="CheckStructure">Runs the structure check and reports its problems.</param>
    /// <param name="FindOutdated">Finds the outdated objects and reports them.</param>
    internal sealed record LinearizationChecks(
        Func<bool> CanCheck,
        Func<PdfLinearization, IReadOnlyList<string>> CheckStructure,
        Func<PdfLinearization, IReadOnlyList<int>> FindOutdated);

    /// <summary>The parameter dictionary's keys (Table F.1).</summary>
    internal static class Names
    {
        public static readonly CosName Linearized = new("Linearized");
        public static readonly CosName L = new("L");
        public static readonly CosName H = new("H");
        public static readonly CosName O = new("O");
        public static readonly CosName E = new("E");
        public static readonly CosName N = new("N");
        public static readonly CosName T = new("T");
        public static readonly CosName P = new("P");
    }
}
