using System.Globalization;
using System.Text;
using Broadside.Content;
using Broadside.Diagnostics;
using Broadside.Objects;
using Broadside.Security;
using Broadside.Structure;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>structure-tree</c> target: a random COS graph read as a structure tree. An input that starts with <c>%PDF-</c> is opened as
/// a file (the corpus seeds, chiefly <c>tagged-structure.pdf</c>, mutated); any other input is split at line feeds into object bodies
/// of a synthetic tagged file: the first line is the inside of the structure tree root dictionary (object 4), the following lines are
/// objects 5, 6, and so on, so mutations wire elements, K arrays, role maps, namespaces, class maps, attributes and the parent and ID
/// trees to each other at random.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.7, §14.8. The walk reads every element through <see cref="PdfStructureTreeRoot.Elements"/> and, iteratively,
/// through <see cref="PdfStructureElement.Children"/>, resolves every role mapping, attribute and language, and runs every lookup.
/// Invariants: lenient reading never throws; every walk ends (the harness times out otherwise); <see cref="PdfStructureTreeRoot.Elements"/>
/// lists each element once; every element's parent chain ends within the depth limit.
/// <para>
/// One input is read through ten content runs (three text extractions and two layout trees, before and after the edit), so each run
/// gets <see cref="NestedContentBudget"/> of nested content instead of the default 64 MiB (<see cref="ContentOptions.MaxNestedContentLength"/>):
/// an input whose forms paint each other many times would otherwise spend ten times the default limit, more than a fuzzer's
/// per-input timeout allows. Every extraction of one input runs under the same limit, so the reading-order and layout invariants
/// compare like with like; form fan-out at the default limit is the business of the content and layout-detection targets.
/// At 1 MiB a page of forms painted many times showed 650,000 glyphs per run, 3.2 s for the ten runs uninstrumented and past the
/// timeout instrumented (fuzz run 50101753899, issue #1020); the work is linear in the budget, so the budget is 128 KiB.
/// </para>
/// </remarks>
internal static class StructureTree
{
    private const int MaxObjects = 256;

    /// <summary>The nested content one content run of this target may execute: 128 KiB, far more than a tagged page's forms hold.</summary>
    private const long NestedContentBudget = 1L << 17;
    private static readonly CosName Layout = new("Layout");
    private static readonly CosName TextAlign = new("TextAlign");

    public static void Target(ReadOnlySpan<byte> data)
    {
        byte[] file = data.StartsWith("%PDF-"u8) ? data.ToArray() : Synthesize(data);
        using PdfDocument? document = OpenOrNull(file);
        if (document is not null)
        {
            Walk(document);
            Edit(document);
        }
    }

    /// <summary>
    /// Edits the tree read (issue #156) and reads it again: a new element with an allocated MCID on the first page and an ID, and the
    /// last top-level element removed. Invariants: edits on any tree a lenient open accepts succeed; the reader sees them at once (the
    /// new element owns its MCID, is found by its ID, and the removed element is gone from <see cref="PdfStructureTreeRoot.Elements"/>).
    /// </summary>
    private static void Edit(PdfDocument document)
    {
        if (document.StructureTree is not { } root || document.Pages.Count == 0 || document.Pages[0].Reference is null)
        {
            return;
        }

        PdfPage page = document.Pages[0];
        IReadOnlyList<PdfStructureElement> children = root.Children;
        PdfStructureElement? removed = children.Count > 0 && root.Elements.Contains(children[^1]) ? children[^1] : null;
        removed?.Remove();

        PdfStructureElement added = root.AddElement(new PdfStructureType("P", PdfStructureNamespace.Pdf20));
        int mcid = added.AddMarkedContent(page).Mcid;
        byte[] id = Guid.NewGuid().ToByteArray();
        added.Id = new CosString(id);
        if (!added.Equals(root.FindElement(page, mcid)) || !added.Equals(root.FindElementById(id)))
        {
            throw new InvalidOperationException("A written element is not found through the parent tree or the ID tree.");
        }

        if (removed is not null && root.Elements.Contains(removed))
        {
            throw new InvalidOperationException("A removed element is still reachable.");
        }

        Walk(document);
    }

    private static PdfDocument? OpenOrNull(byte[] file)
    {
        try
        {
            return PdfDocument.Open(file);
        }
        catch (Exception exception) when (exception is DiagnosticException or PdfPasswordException or PdfEncryptionNotSupportedException or PdfCertificateException)
        {
            return null;
        }
    }

    private static void Walk(PdfDocument document)
    {
        _ = (document.MarkInfo.Marked, document.MarkInfo.UserProperties, document.MarkInfo.Suspects);
        if (document.StructureTree is not { } root)
        {
            return;
        }

        _ = (root.Namespaces, root.ParentTreeNextKey, root.RoleMap, root.ClassMap, root.PronunciationLexicon, root.AssociatedFiles);
        var listed = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfStructureElement element in root.Elements)
        {
            if (!listed.Add(element.Dictionary))
            {
                throw new InvalidOperationException("Elements lists an element twice.");
            }

            int steps = 0;
            for (PdfStructureElement? ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (++steps > 256)
                {
                    throw new InvalidOperationException("An element's parent chain does not end within the depth limit.");
                }
            }

            if (element.Id is { } id)
            {
                _ = root.FindElementById(id.Bytes);
            }
        }

        var seen = new HashSet<PdfStructureElement>();
        var stack = new Stack<PdfStructureElement>(root.Children);
        while (stack.TryPop(out PdfStructureElement? element))
        {
            if (!seen.Add(element))
            {
                continue;
            }

            _ = (element.StandardType, element.RoleMapping, element.Namespace.Kind, element.EffectiveLanguage, element.PhoneticAlphabet, element.Revision);
            _ = (element.Attributes, element.ClassAttributes, element.GetAttributeValue(Layout, TextAlign), element.References, element.Page);
            foreach (PdfAttributeObject attributes in element.Attributes)
            {
                _ = (attributes.Owner, attributes.Namespace, (attributes as PdfUserPropertiesAttributes)?.Properties, (attributes as PdfTableAttributes)?.Headers);
            }

            foreach (PdfStructureItem item in element.Children)
            {
                switch (item)
                {
                    case PdfStructureElement child:
                        stack.Push(child);
                        break;
                    case PdfObjectReference reference:
                        _ = root.FindElementForObject(reference.ReferencedObject);
                        break;
                    case PdfMarkedContentReference content when content.ContentStream is { } stream:
                        _ = root.FindElement(stream, content.Mcid);
                        break;
                }
            }
        }

        foreach (PdfPage page in document.Pages)
        {
            _ = root.GetMarkedContentElements(page);
            CheckReadingOrder(page);
        }

        // Tagged-PDF validation (issue #528) walks the same tree against the containment table: it ends and reports, never throws.
        _ = document.ValidateTaggedPdf(PdfTaggedPdfConformance.TaggedPdf).Violations.Count;
        _ = document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion).Violations.Count;

        CheckLayout(document.ExtractLayout(new Broadside.Layout.LayoutOptions().WithContentOptions(RunOptions())));
        if (document.Pages.Count > 0)
        {
            CheckLayout(document.Pages[0].ExtractLayout(new Broadside.Layout.LayoutOptions().WithContentOptions(RunOptions())));
        }
    }

    /// <summary>
    /// Checks a layout tree built from the structure tree (issue #186): every node is reached once with its parent set, every extent's
    /// ranges lie within its page and within its parent's extent on that page, table cells have spans of at least 1 and grid positions
    /// inside the table, and every node's text assembles.
    /// </summary>
    internal static void CheckLayout(Broadside.Layout.LayoutTree tree)
    {
        var seen = new HashSet<Broadside.Layout.LayoutNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Broadside.Layout.LayoutNode>([tree.Root]);
        while (stack.TryPop(out Broadside.Layout.LayoutNode? node))
        {
            if (!seen.Add(node))
            {
                throw new InvalidOperationException("A layout node is reached twice.");
            }

            _ = node.Text;
            foreach (Broadside.Layout.LayoutExtent extent in node.Extents)
            {
                Broadside.Text.TextPage text = extent.Page.Text;
                if (extent.GlyphStart < 0 || extent.GlyphCount < 0 || extent.GlyphStart + extent.GlyphCount > text.Glyphs.Count
                    || extent.TextStart < 0 || extent.TextLength < 0 || extent.TextStart + extent.TextLength > text.Text.Length)
                {
                    throw new InvalidOperationException("A layout extent's range lies outside its page.");
                }

                if (node.Parent is { } parent
                    && !parent.Extents.Any(outer => ReferenceEquals(outer.Page, extent.Page) && outer.GlyphStart <= extent.GlyphStart && extent.GlyphStart + extent.GlyphCount <= outer.GlyphStart + outer.GlyphCount))
                {
                    throw new InvalidOperationException("A layout extent is not inside its parent's.");
                }
            }

            if (node is Broadside.Layout.LayoutTableCell cell
                && (cell.RowSpan < 1 || cell.ColumnSpan < 1
                    || (cell.Row >= 0 && node.Parent?.Parent is Broadside.Layout.LayoutTable table && (cell.Row + cell.RowSpan > table.RowCount || cell.Column + cell.ColumnSpan > table.ColumnCount))))
            {
                throw new InvalidOperationException("A table cell lies outside its table's grid.");
            }

            foreach (Broadside.Layout.LayoutNode child in node.Children)
            {
                if (!ReferenceEquals(child.Parent, node))
                {
                    throw new InvalidOperationException("A layout node's parent is not the node holding it.");
                }

                stack.Push(child);
            }
        }
    }

    /// <summary>
    /// Extracts the page's text in structure order (issue #185) and checks it: the glyphs' text ranges follow each other to the end of
    /// the text, and with artifacts included every glyph content order shows is there exactly once, whatever the tree says.
    /// </summary>
    private static void CheckReadingOrder(PdfPage page)
    {
        var everything = new Broadside.Text.TextExtractionOptions().WithArtifacts().WithAlternateDescriptions().WithExpansions().WithContentOptions(RunOptions());
        Broadside.Text.TextPage ordered = page.ExtractText(everything);
        Broadside.Text.TextPage content = page.ExtractText(new Broadside.Text.TextExtractionOptions().WithArtifacts().WithReadingOrder(Broadside.Text.TextReadingOrder.Content).WithContentOptions(RunOptions()));
        Broadside.Text.TextPage real = page.ExtractText(new Broadside.Text.TextExtractionOptions().WithContentOptions(RunOptions()));
        foreach (Broadside.Text.TextPage text in (Broadside.Text.TextPage[])[ordered, real])
        {
            int expectedStart = 0;
            foreach (Broadside.Text.TextGlyph glyph in text.Glyphs)
            {
                if (glyph.TextStart != expectedStart || glyph.TextLength < 0)
                {
                    throw new InvalidOperationException($"A glyph's text starts at {glyph.TextStart} with {glyph.TextLength} units; expected {expectedStart}.");
                }

                expectedStart += glyph.TextLength;
            }

            if (expectedStart != text.Text.Length)
            {
                throw new InvalidOperationException($"The glyphs' text ends at {expectedStart}, the text at {text.Text.Length}.");
            }

            _ = text.PlainText;
        }

        if (ordered.Glyphs.Count != content.Glyphs.Count
            || !Keys(ordered).SequenceEqual(Keys(content))
            || real.Glyphs.Count > ordered.Glyphs.Count)
        {
            throw new InvalidOperationException($"Structure order has {ordered.Glyphs.Count} glyphs ({real.Glyphs.Count} without artifacts), content order {content.Glyphs.Count}.");
        }

        static IEnumerable<(double X, double Y, uint Code)> Keys(Broadside.Text.TextPage text) =>
            text.Glyphs.Select(static glyph => (glyph.Origin.X, glyph.Origin.Y, glyph.CharacterCode)).Order();
    }

    /// <summary>The options of every content run of this target: the defaults, with <see cref="NestedContentBudget"/>.</summary>
    private static ContentOptions RunOptions() => new ContentOptions().WithMaxNestedContentLength(NestedContentBudget);

    /// <summary>Builds a one-page tagged file whose structure tree root and objects 5 onward are the input's lines.</summary>
    private static byte[] Synthesize(ReadOnlySpan<byte> data)
    {
        string[] lines = Encoding.Latin1.GetString(data).Split('\n', MaxObjects);

        // The page's content and font follow the input's objects, so the input numbers its objects from 5 whatever its length; the
        // content shows MCIDs 0 to 2, an artifact and unmarked text, for structure-order text extraction.
        int content = lines.Length + 4;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 4 0 R /Lang (en) >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 {content + 1} 0 R >> >> /MediaBox [0 0 612 792] /Contents {content} 0 R /StructParents 0 >>",
            $"<< /Type /StructTreeRoot {lines[0]} >>",
        };
        objects.AddRange(lines.Skip(1));
        const string shown = "BT /F1 12 Tf 72 700 Td /P <</MCID 0>> BDC (a) Tj EMC /P <</MCID 1>> BDC (b) Tj EMC /Artifact BMC (c) Tj EMC /P <</MCID 2>> BDC (d) Tj EMC (e) Tj ET";
        objects.Add($"<< /Length {shown.Length} >>\nstream\n{shown}\nendstream");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

        var text = new StringBuilder("%PDF-2.0\n");
        var offsets = new List<int>();
        for (int index = 0; index < objects.Count; index++)
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        int xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /ID [<00> <00>] >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }
}
