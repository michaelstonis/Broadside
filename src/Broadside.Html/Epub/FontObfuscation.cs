using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Broadside.Html.Epub;

/// <summary>
/// The encryption file of a publication: which resources are obfuscated fonts, and the font obfuscation algorithm that restores them.
/// Any other encryption is DRM, which the converter does not open.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4.2.6.3.2 (the encryption file), §4.4.3 (the obfuscation key: the SHA-1 digest of the UTF-8 unique identifier with
/// U+0020, U+0009, U+000D and U+000A removed), §4.4.4 (the algorithm: the first 1040 bytes XORed with the key, cycling through its 20
/// bytes) and §4.4.5 (an <c>EncryptedData</c> whose <c>EncryptionMethod</c> is <c>http://www.idpf.org/2008/embedding</c> and whose
/// <c>CipherReference</c> names the font).
/// </remarks>
internal sealed class FontObfuscation
{
    /// <summary>The algorithm URI of EPUB font obfuscation (EPUB 3.3 §4.4.5).</summary>
    public const string IdpfAlgorithm = "http://www.idpf.org/2008/embedding";

    /// <summary>The algorithm URI of an older font obfuscation some reading systems wrote; its fonts are not restored.</summary>
    public const string AdobeAlgorithm = "http://ns.adobe.com/pdf/enc#RC";

    /// <summary>The number of leading bytes obfuscated (EPUB 3.3 §4.4.4).</summary>
    private const int ObfuscatedLength = 1040;

    private readonly HashSet<string> _idpf = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsupported = new(StringComparer.Ordinal);

    /// <summary>Gets a reader of a publication without an encryption file.</summary>
    public static FontObfuscation None { get; } = new();

    /// <summary>Reads <c>META-INF/encryption.xml</c> from <paramref name="container"/>.</summary>
    /// <exception cref="NotSupportedException">A resource is encrypted by anything but font obfuscation: the publication has DRM.</exception>
    public static FontObfuscation Read(OcfContainer container)
    {
        if (EpubXml.Load(container.Read("META-INF/encryption.xml")) is not { } document)
        {
            return None;
        }

        var result = new FontObfuscation();
        foreach (XElement data in document.DescendantsNamed("EncryptedData"))
        {
            string? algorithm = data.ElementsNamed("EncryptionMethod").FirstOrDefault()?.Attr("Algorithm");
            string? uri = data.DescendantsNamed("CipherReference").FirstOrDefault()?.Attr("URI");
            string? path = uri is null ? null : OcfContainer.Combine(string.Empty, uri);
            switch (algorithm)
            {
                case IdpfAlgorithm when path is not null:
                    _ = result._idpf.Add(path);
                    break;
                case AdobeAlgorithm when path is not null:
                    _ = result._unsupported.Add(path);
                    break;
                default:
                    throw new NotSupportedException("The EPUB publication is encrypted (DRM); Broadside does not open protected publications.");
            }
        }

        return result;
    }

    /// <summary>Returns <paramref name="bytes"/> as stored, restored when the resource at <paramref name="path"/> is an obfuscated font, or null when it cannot be restored.</summary>
    public byte[]? Restore(string path, byte[] bytes, string? uniqueIdentifier)
    {
        if (_unsupported.Contains(path))
        {
            return null;
        }

        if (!_idpf.Contains(path))
        {
            return bytes;
        }

        if (uniqueIdentifier is null)
        {
            return null;
        }

        byte[] key = Key(uniqueIdentifier);
        byte[] restored = (byte[])bytes.Clone();
        Apply(restored, key);
        return restored;
    }

    /// <summary>The obfuscation key of <paramref name="uniqueIdentifier"/> (EPUB 3.3 §4.4.3).</summary>
    internal static byte[] Key(string uniqueIdentifier)
    {
        var compact = new StringBuilder(uniqueIdentifier.Length);
        foreach (char c in uniqueIdentifier)
        {
            if (c is not (' ' or '\t' or '\r' or '\n'))
            {
                _ = compact.Append(c);
            }
        }

#pragma warning disable CA5350 // The format specifies SHA-1; the digest is a key derivation for obfuscation, not a security measure.
        return SHA1.HashData(Encoding.UTF8.GetBytes(compact.ToString()));
#pragma warning restore CA5350
    }

    /// <summary>XORs the first 1040 bytes of <paramref name="font"/> with <paramref name="key"/> (EPUB 3.3 §4.4.4); applying it twice restores the input.</summary>
    internal static void Apply(Span<byte> font, ReadOnlySpan<byte> key)
    {
        int length = Math.Min(font.Length, ObfuscatedLength);
        for (int i = 0; i < length; i++)
        {
            font[i] ^= key[i % key.Length];
        }
    }
}
