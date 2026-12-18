using System.Security.Cryptography.X509Certificates;
using Broadside.Diagnostics;
using Broadside.Signatures;
using Broadside.Tests.Signatures;
using Broadside.TestSupport;

namespace Broadside.Tests.Writing;

/// <summary>
/// Files the check step of issue #533 lets a PDF/A save claim conformance for, validated by veraPDF: an embedded file that is
/// PDF/A-2b itself (rule 6.8-5, PDF/A-4 6.9-3), which the check verifies instead of reporting every embedded file, and a PDF/A-2b
/// file signed by an incremental update (6.4.3). A failure lists the veraPDF rules the file breaks.
/// </summary>
[Trait("Category", "VeraPdf")]
public sealed class PdfARulesFromVeraPdfVeraPdfTests
{
    [Theory]
    [InlineData(PdfAConformance.PdfA2b, "2b")]
    [InlineData(PdfAConformance.PdfA4, "4")]
    public void A_document_embedding_a_pdf_a_2b_file_saved_as_pdf_a_passes_verapdf(PdfAConformance conformance, string flavour)
    {
        using PdfDocument document = PdfDocument.Create(new PdfOptions().UseStrict());
        PdfARulesFromVeraPdfTests.AddEmbeddedFile(document, "inner.pdf", PdfARulesFromVeraPdfTests.ConformantFile(PdfAConformance.PdfA2b));
        using var output = new MemoryStream();

        document.Save(output, new PdfSaveOptions().WithPdfAConformance(conformance));

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Kind == SavingDiagnostics.PdfANonConformant);
        Assert.Empty(VeraPdf.FailedRules(output.ToArray(), flavour));
    }

    [Fact]
    public void A_pdf_a_2b_file_signed_by_an_incremental_update_passes_verapdf()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PDF/A signer");
        byte[] signed;
        using (PdfDocument document = PdfDocument.Open(PdfARulesFromVeraPdfTests.ConformantFile(PdfAConformance.PdfA2b)))
        {
            signed = SignatureValidationTests.Sign(document, new PdfCertificateSigner(certificate));
        }

        using (PdfDocument reopened = PdfDocument.Open(signed))
        {
            Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA2b).Violations);
        }

        Assert.Empty(VeraPdf.FailedRules(signed, "2b"));
    }
}
