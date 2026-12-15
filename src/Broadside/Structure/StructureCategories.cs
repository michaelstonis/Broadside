namespace Broadside.Structure;

/// <summary>The category each standard structure type has by itself, before its context is looked at.</summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.1 and the Category column of Tables 364 to 375; ISO/TS 32005 Tables 2 and 3 for the types only the PDF 1.7
/// namespace has. <c>FENote</c>, <c>Link</c>, <c>Annot</c>, <c>Form</c>, <c>Figure</c>, <c>Formula</c> and <c>Artifact</c>
/// ("Grouping, Block or Inline") and <c>L</c> ("Block or Inline") have none: §14.8.4.1 decides from where they are used.
/// <c>Caption</c> ("Grouping or Block") is taken as block level, the one of its two categories that places content.
/// </remarks>
internal static class StructureCategories
{
    /// <summary>
    /// The category of standard type <paramref name="type"/> when its type alone decides it; <see langword="null"/> when the type
    /// can be block level or inline level, or is not a standard type of the PDF 1.7 or PDF 2.0 namespace.
    /// </summary>
    public static PdfStructureCategory? Fixed(string type) => type switch
    {
        "Document" or "DocumentFragment" => PdfStructureCategory.Document,
        "Part" or "Sect" or "Div" or "Aside" or "NonStruct" or "Title" or "Art" or "BlockQuote" or "TOC" or "TOCI" or "Index" or "Private"
            => PdfStructureCategory.Grouping,
        "P" or "H" or "Table" or "Caption" => PdfStructureCategory.Block,
        "Sub" or "Lbl" or "Span" or "Em" or "Strong" or "Ruby" or "RB" or "RT" or "RP" or "Warichu" or "WT" or "WP"
            or "Quote" or "Note" or "Reference" or "BibEntry" or "Code" => PdfStructureCategory.Inline,
        "LI" or "LBody" or "TR" or "TH" or "TD" or "THead" or "TBody" or "TFoot" => PdfStructureCategory.Internal,
        _ when StandardStructureTypes.IsHn(type) => PdfStructureCategory.Block,
        _ => null,
    };

    /// <summary>Whether standard type <paramref name="type"/> is block level or inline level depending on where it is used (§14.8.4.1).</summary>
    public static bool IsContextual(string type) => type is "FENote" or "Link" or "Annot" or "Form" or "L" or "Figure" or "Formula" or "Artifact";

    /// <summary>Whether an element of standard type <paramref name="type"/> has no structural meaning, so what is inside it is used where it is (Table 365).</summary>
    public static bool IsTransparent(string type) => type is "NonStruct" or "Private";
}
