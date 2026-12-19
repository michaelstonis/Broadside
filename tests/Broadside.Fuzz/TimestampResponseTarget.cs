using System.Formats.Asn1;
using Broadside.Signatures;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>timestamp-response</c> target (issue #195): the input is an RFC 3161 <c>TimeStampResp</c> read by
/// <see cref="TimestampProtocol.ReadResponse"/> against a fixed request (SHA-256 imprint of 32 bytes 0x5A, nonce 0x4142434445464748,
/// no policy, certificates requested). The only documented outcome besides a token is <see cref="PdfTimestampException"/>; anything
/// else escaping is a finding. Invariant: a returned token is the encoding of one value inside the input, so no longer than it.
/// </summary>
/// <remarks>
/// RFC 3161 §2.4.2; ISO 32000-2 §12.8.3.3.1 and §12.8.5. The smoke runner feeds whole corpus files, which are no responses: an input
/// starting with <c>%PDF-</c> is turned into <see cref="ValidResponse"/> with up to 16 bytes changed at positions the file's bytes
/// choose, so its mutations corrupt a response that answers the request. <c>--seeds</c> writes <see cref="Seeds"/>.
/// </remarks>
internal static class TimestampResponseTarget
{
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    private static readonly byte[] Nonce = [0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48];

    private static readonly byte[] Imprint = [.. Enumerable.Repeat((byte)0x5A, 32)];

    private static readonly Lazy<byte[]> Valid = new(ValidResponse);

    public static void Target(ReadOnlySpan<byte> data)
    {
        byte[] response = data.StartsWith("%PDF-"u8) ? Perturb(data) : data.ToArray();
        byte[] token;
        try
        {
            token = TimestampProtocol.ReadResponse(response, Sha256Oid, Imprint, Nonce, policy: null, requestedCertificates: true);
        }
        catch (PdfTimestampException) when (!response.AsSpan().SequenceEqual(Valid.Value))
        {
            return;
        }

        if (token.Length == 0 || token.Length > response.Length)
        {
            throw new InvalidOperationException($"A {token.Length}-byte token from a {response.Length}-byte response.");
        }
    }

    /// <summary>
    /// A granted response that answers the target's request: a token whose SignedData has the authority's certificates (an empty
    /// set), one signer (an empty SignerInfo: the client does not verify the signature) and a TSTInfo with the request's imprint and
    /// nonce, an accuracy, ordering false and a TSA name.
    /// </summary>
    public static byte[] ValidResponse() => Build(new Shape());

    /// <summary>
    /// The seeds <c>--seeds</c> writes (issue #617): <see cref="ValidResponse"/> and one response per way the client turns a response
    /// down or reads it differently, so the scheduled run starts from each path rather than reaching them by mutation alone. Every
    /// PKIStatus with and without status strings and failure bits, a granted response without a token, tokens of other content
    /// types, without a TSTInfo or with two signers, imprints of another algorithm or value, without or with another nonce, without
    /// certificates, with CRLs and with TSTInfo extensions, and a response cut short.
    /// </summary>
    public static IEnumerable<byte[]> Seeds()
    {
        yield return ValidResponse();
        yield return Build(new Shape { Status = 1 });
        for (int status = 2; status <= 6; status++)
        {
            yield return Build(new Shape { Status = status });
            yield return Build(new Shape { Status = status, Text = ["refused", "try later"], FailureBits = [0x80, 0x00, 0x03] });
        }

        yield return Build(new Shape { Status = 2, FailureBits = [0xA4, 0x01, 0xC0, 0x40], Unknown = true });
        yield return Build(new Shape { StatusNotInteger = true });
        yield return Build(new Shape { Token = false });
        yield return Build(new Shape { ContentType = "1.2.840.113549.1.7.1" });
        yield return Build(new Shape { EncapsulatedType = "1.2.840.113549.1.7.1" });
        yield return Build(new Shape { Encapsulated = false });
        yield return Build(new Shape { Signers = 2 });
        yield return Build(new Shape { ImprintAlgorithm = "1.3.14.3.2.26" });
        yield return Build(new Shape { Imprint = [.. Enumerable.Repeat((byte)0xA5, 32)] });
        yield return Build(new Shape { Nonce = null });
        yield return Build(new Shape { Nonce = [0x01, 0x02] });
        yield return Build(new Shape { Certificates = false });
        yield return Build(new Shape { Crls = true });
        yield return Build(new Shape { Extensions = true });
        byte[] valid = ValidResponse();
        yield return valid[..(valid.Length / 2)];
    }

    private static byte[] Build(Shape shape)
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.3.6.1.4.1.32473.1.1");
            using (info.PushSequence())
            {
                using (info.PushSequence())
                {
                    info.WriteObjectIdentifier(shape.ImprintAlgorithm);
                }

                info.WriteOctetString(shape.Imprint);
            }

            info.WriteInteger(7);
            info.WriteGeneralizedTime(new DateTimeOffset(2026, 10, 14, 12, 0, 0, TimeSpan.Zero));
            using (info.PushSequence())
            {
                info.WriteInteger(1);
            }

            info.WriteBoolean(false);
            if (shape.Nonce is { } nonce)
            {
                info.WriteIntegerUnsigned(nonce);
            }

            using (info.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            {
                info.WriteCharacterString(UniversalTagNumber.IA5String, "tsa", new Asn1Tag(TagClass.ContextSpecific, 1));
            }

            if (shape.Extensions)
            {
                using (info.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                using (info.PushSequence())
                {
                    info.WriteObjectIdentifier("1.3.6.1.4.1.32473.1.2");
                    info.WriteOctetString([0x05, 0x00]);
                }
            }
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                if (shape.StatusNotInteger)
                {
                    writer.WriteBoolean(true);
                }
                else
                {
                    writer.WriteInteger(shape.Status);
                }

                if (shape.Text is { } text)
                {
                    using (writer.PushSequence())
                    {
                        foreach (string line in text)
                        {
                            writer.WriteCharacterString(UniversalTagNumber.UTF8String, line);
                        }
                    }
                }

                if (shape.Unknown)
                {
                    writer.WriteOctetString([0x01]);
                }

                if (shape.FailureBits is { } bits)
                {
                    writer.WriteBitString(bits);
                }
            }

            if (shape.Token)
            {
                WriteToken(writer, shape, info.Encode());
            }
        }

        return writer.Encode();
    }

    private static void WriteToken(AsnWriter writer, Shape shape, byte[] tstInfo)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(shape.ContentType);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(3);
                using (writer.PushSetOf())
                {
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(shape.EncapsulatedType);
                    if (shape.Encapsulated)
                    {
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                        {
                            writer.WriteOctetString(tstInfo);
                        }
                    }
                }

                if (shape.Certificates)
                {
                    using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                    {
                    }
                }

                if (shape.Crls)
                {
                    using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                    {
                    }
                }

                using (writer.PushSetOf())
                {
                    for (int signer = 0; signer < shape.Signers; signer++)
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteInteger(1 + signer);
                        }
                    }
                }
            }
        }
    }

    /// <summary>What <see cref="Build"/> writes; the defaults are <see cref="ValidResponse"/>.</summary>
    private sealed record Shape
    {
        public int Status { get; init; }

        public bool StatusNotInteger { get; init; }

        public string[]? Text { get; init; }

        public byte[]? FailureBits { get; init; }

        public bool Unknown { get; init; }

        public bool Token { get; init; } = true;

        public string ContentType { get; init; } = "1.2.840.113549.1.7.2";

        public string EncapsulatedType { get; init; } = TimestampProtocol.TstInfoOid;

        public bool Encapsulated { get; init; } = true;

        public int Signers { get; init; } = 1;

        public string ImprintAlgorithm { get; init; } = Sha256Oid;

        public byte[] Imprint { get; init; } = TimestampResponseTarget.Imprint;

        public byte[]? Nonce { get; init; } = TimestampResponseTarget.Nonce;

        public bool Certificates { get; init; } = true;

        public bool Crls { get; init; }

        public bool Extensions { get; init; }
    }

    private static byte[] Perturb(ReadOnlySpan<byte> file)
    {
        byte[] response = ValidResponse();
        ReadOnlySpan<byte> choices = file.Length > 8 ? file[8..] : [];
        for (int index = 0; index + 1 < choices.Length && index < 32; index += 2)
        {
            response[choices[index] % response.Length] ^= choices[index + 1];
        }

        return response;
    }
}
