using System.Text;
using Broadside.Html;
using Broadside.Html.Epub;
using Broadside.TestSupport;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>epub-container</c> target (issue #841): the OCF container, package document, navigation and NCX readers and the EPUB
/// conversion. An input that starts with a ZIP signature is read as a publication; any other input is placed, as text, into an
/// otherwise valid publication in turn as its container file, package document, navigation document, NCX, encryption file and
/// content document, so mutated corpus files reach the XML readers inside a well-formed container. Inputs of at most
/// <see cref="MaxConvertLength"/> bytes are also laid out. An invalid publication may throw <see cref="InvalidDataException"/> and an
/// encrypted one <see cref="NotSupportedException"/>; anything else is a finding.
/// </summary>
/// <remarks>EPUB 3.3 §4 (OCF), §4.4 (font obfuscation), §5 (package document) and §7 (navigation document).</remarks>
internal static class EpubTarget
{
    /// <summary>The longest input also laid out, which costs far more than reading.</summary>
    private const int MaxConvertLength = 8192;

    private static readonly EpubOptions Options = EpubOptions.Default
        .WithLimits(2_000, 1 << 20, 8 << 20, 16)
        .WithHtmlOptions(HtmlOptions.Default.WithLimits(1 << 20, 128, 10_000));

    public static void Container(ReadOnlySpan<byte> data)
    {
        bool convert = data.Length <= MaxConvertLength;
        if (data.StartsWith("PK"u8))
        {
            Read(data.ToArray(), convert);
            return;
        }

        string text = Encoding.UTF8.GetString(data);
        Read(Replace(EpubSamples.Epub3(), "META-INF/container.xml", text), convert: false);
        Read(Replace(EpubSamples.Epub3(), "OEBPS/content.opf", text), convert: false);
        Read(Replace(EpubSamples.Epub3(), "OEBPS/nav.xhtml", text), convert: false);
        Read(Replace(EpubSamples.Epub2(), "toc.ncx", text), convert: false);
        Read(Replace(EpubSamples.Epub3(), "META-INF/encryption.xml", text), convert: false);
        Read(Replace(EpubSamples.Epub3(), "OEBPS/text/chapter2.xhtml", text), convert);
    }

    private static byte[] Replace(EpubBuilder epub, string path, string text) => epub.Add(path, text).Build();

    private static void Read(byte[] epub, bool convert)
    {
        try
        {
            using var conversion = new EpubConversion(new MemoryStream(epub, writable: false), Options);
            _ = conversion.ContentPaths.Count();
            if (convert)
            {
                using PdfDocument pdf = conversion.Create(null);
                _ = pdf.Pages.Count;
            }
        }
        catch (InvalidDataException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }
}
