namespace Broadside.Office.Docx.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void A_paragraph_becomes_text()
    {
        var package = new DocxPackageBuilder { Body = DocxPackageBuilder.P("Hello, world.") };
        using PdfDocument pdf = Docx.Convert(package);
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.Contains("Hello, world.", Docx.Text(reopened), StringComparison.Ordinal);
        Assert.Contains("P", Docx.Types(reopened));
    }
}
