using Broadside.Diagnostics;
using Broadside.Structure;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>Lists from the numbering part (ISO/IEC 29500-1 §17.9): formats, text around the number, nesting, continuation and restarts.</summary>
public sealed class NumberingTests
{
    [Fact]
    public void Bulleted_paragraphs_become_a_tagged_list()
    {
        string body = Item("Apples", 1) + Item("Pears", 1) + Item("Plums", 1);
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        PdfStructureElement list = Assert.Single(Docx.Elements(pdf), static e => e.StructureType?.Value == "L");
        Assert.Equal(3, Docx.Descendants(list).Count(static e => e.StructureType?.Value == "LI"));
        Assert.Contains("•", Docx.Text(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Numbered_levels_nest_with_their_own_formats()
    {
        string body = Item("Definitions", 2) + Item("Terms", 2, 1) + Item("Words", 2, 2) + Item("Phrases", 2, 1) + Item("Scope", 2);
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        string text = Docx.Text(pdf);
        Assert.Contains("1.", text, StringComparison.Ordinal);
        Assert.Contains("(a)", text, StringComparison.Ordinal);
        Assert.Contains("i)", text, StringComparison.Ordinal);
        Assert.Contains("(b)", text, StringComparison.Ordinal);
        Assert.Contains("2.", text, StringComparison.Ordinal);
        PdfStructureElement[] lists = [.. Docx.Elements(pdf).Where(static e => e.StructureType?.Value == "L")];
        Assert.Equal(3, lists.Length);
    }

    [Fact]
    public void Numbering_continues_across_an_interrupting_paragraph()
    {
        string body = Item("First", 2) + Item("Second", 2) + P("An interruption.") + Item("Third", 2);
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        string text = Docx.Text(pdf);
        Assert.Contains("3.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1. Third", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_start_override_restarts_a_new_instance()
    {
        string numbering = DefaultNumbering + "<w:num w:numId=\"3\"><w:abstractNumId w:val=\"1\"/><w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"5\"/></w:lvlOverride></w:num>";
        string body = Item("Five", 3) + Item("Six", 3);
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Numbering = numbering, Body = body }));

        string text = Docx.Text(pdf);
        Assert.Contains("5.", text, StringComparison.Ordinal);
        Assert.Contains("6.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Upper_formats_and_list_styles_from_the_style_chain_are_honored()
    {
        string numbering = "<w:abstractNum w:abstractNumId=\"7\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"upperRoman\"/><w:lvlText w:val=\"Article %1\"/></w:lvl></w:abstractNum><w:num w:numId=\"9\"><w:abstractNumId w:val=\"7\"/></w:num>";
        string styles = DefaultStyles + "<w:style w:type=\"paragraph\" w:styleId=\"Article\"><w:name w:val=\"Article\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:numPr><w:numId w:val=\"9\"/></w:numPr></w:pPr></w:style>";
        string body = P("Purpose", "Article") + P("Term", "Article");
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Numbering = numbering, Styles = styles, Body = body }));

        string text = Docx.Text(pdf);
        Assert.Contains("Article I", text, StringComparison.Ordinal);
        Assert.Contains("Article II", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Number_text_with_other_levels_is_simplified_and_reported()
    {
        string numbering = "<w:abstractNum w:abstractNumId=\"4\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.%2.\"/></w:lvl></w:abstractNum><w:num w:numId=\"4\"><w:abstractNumId w:val=\"4\"/></w:num>";
        string body = Item("Parent", 4) + Item("Child", 4, 1);
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Numbering = numbering, Body = body });

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxNumberingSimplified));
    }

    [Fact]
    public void A_paragraph_whose_numbering_is_undefined_is_a_plain_paragraph()
    {
        string body = Item("Not a list", 42);
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        Assert.DoesNotContain("L", Docx.Types(pdf));
        Assert.Contains("Not a list", Docx.Text(pdf), StringComparison.Ordinal);
    }
}
