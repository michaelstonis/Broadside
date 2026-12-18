using Broadside.Forms;
using Broadside.Signatures;
using Broadside.Signatures.Validation;

namespace Broadside.Fuzz;

/// <summary>
/// The signature validation targets (issue #196). <c>signature-validation</c> opens the input as a whole file and validates every
/// signature; invariants: validation never throws, a signature is valid exactly when it has no problem other than a warning, and a certificate path exists
/// exactly when a signer certificate was found, starting with it; modification detection (issue #199) reports changes only after a
/// signed revision inside the file and makes a signature with a change it does not permit invalid; a time-stamp token's status follows
/// its problems as a signature's does, and a revocation is listed only for a certificate of the path (issue #197). <c>cms</c> decodes
/// the input as the <c>Contents</c> of a signature (a CMS <c>ContentInfo</c>, zero padding allowed) and, when it decodes, reads a
/// timestamp token's TSTInfo from its content and decodes the revocation information and time-stamp tokens it carries (issue #197);
/// invariant: none of it throws. <c>ocsp-response</c> and <c>crl</c> (issue #197) decode the input as an OCSP response and a CRL, and
/// look a serial number up in the CRL; invariant: neither throws. <c>signature-validation</c> also reads every entry of the typed
/// views over each signature field's seed value, certificate seed value and signature dictionary, and over the legal content
/// attestations (issue #526); invariant: no entry throws, whatever the dictionaries hold.
/// </summary>
/// <remarks>ISO 32000-2 §12.7.5.5, §12.8.1, §12.8.3.3.1, §12.8.3.3.2, §12.8.5, §12.8.7; RFC 5652 §5 and §10.2.1; RFC 3161 §2.4.2; RFC 6960 §4.2.1; RFC 5280 §5.1.</remarks>
internal static class SignatureValidationTarget
{
    private static readonly PdfEngine Engine = new(new PdfOptions().UseSystemFontResolver(null));

    public static void Target(ReadOnlySpan<byte> data)
    {
        using PdfDocument? document = FuzzTargets.OpenOrNull(data, Engine);
        if (document is null)
        {
            return;
        }

        foreach (PdfSignatureValidation validation in document.ValidateSignatures())
        {
            if ((validation.Status == PdfSignatureStatus.Valid) != validation.Problems.All(static problem => problem.IsWarning))
            {
                throw new InvalidOperationException($"Status {validation.Status} with {validation.Problems.Count} problems.");
            }

            if ((validation.SignerCertificate is null) != (validation.CertificatePath.Count == 0)
                || (validation.SignerCertificate is { } signer && !ReferenceEquals(signer, validation.CertificatePath[0])))
            {
                throw new InvalidOperationException("The certificate path does not start with the signer certificate.");
            }

            if (validation.Timestamp is { } timestamp && (timestamp.Status == PdfSignatureStatus.Valid) != (timestamp.Problems.Count == 0))
            {
                throw new InvalidOperationException($"Time-stamp status {timestamp.Status} with {timestamp.Problems.Count} problems.");
            }

            if (validation.Revocations.Any(revocation => !validation.CertificatePath.Contains(revocation.Certificate)))
            {
                throw new InvalidOperationException("A revocation names a certificate outside the path.");
            }

            // Modification detection (issue #199): changes follow a known signed revision, within the file's revisions, and a change
            // that is not permitted is reported.
            if (validation.Modifications.Count > 0 && validation.SignedRevision is not { } signed)
            {
                throw new InvalidOperationException("Modifications without a signed revision.");
            }

            if (validation.SignedRevision is { } revision
                && (revision < 0 || revision >= document.Revisions.Count || validation.Modifications.Any(change => change.Revision <= revision || change.Revision >= document.Revisions.Count)))
            {
                throw new InvalidOperationException("A modification or the signed revision is outside the file's revisions.");
            }

            if (validation.Modifications.Any(static change => !change.IsPermitted) && validation.Status != PdfSignatureStatus.Invalid)
            {
                throw new InvalidOperationException("A change that is not permitted left the signature not invalid.");
            }
        }

        ReadViews(document);
    }

    /// <summary>Reads every entry of the seed value, signature dictionary and legal attestation views (ISO 32000-2 Tables 237, 238, 255, 256, 264).</summary>
    private static void ReadViews(PdfDocument document)
    {
        foreach (PdfSignatureField field in document.AcroForm?.AllFields.OfType<PdfSignatureField>() ?? [])
        {
            if (field.Seed is { } seed)
            {
                _ = (seed.RequiredConstraints, seed.Filter, seed.SubFilters.Count, seed.DigestMethods.Count, seed.Version, seed.Reasons.Count);
                _ = (seed.ModificationPermissions, seed.TimestampUrl, seed.TimestampRequired, seed.LegalAttestations.Count, seed.AddRevocationInfo);
                _ = (seed.LockDocument, seed.AppearanceFilter);
                if (seed.Certificate is { } certificate)
                {
                    _ = (certificate.RequiredConstraints, certificate.Subjects.Count, certificate.SubjectDistinguishedNames.Count, certificate.KeyUsages.Count);
                    _ = (certificate.Issuers.Count, certificate.PolicyOids.Count, certificate.Url, certificate.AddressType, certificate.SignaturePolicyOid);
                    _ = (certificate.SignaturePolicyHashValue, certificate.SignaturePolicyHashAlgorithm, certificate.SignaturePolicyCommitmentTypes.Count);
                }
            }

            if (field.Signature is { } signature)
            {
                _ = (signature.IsDocumentTimestamp, signature.Filter, signature.SubFilter, signature.Name, signature.SigningTime, signature.Location);
                _ = (signature.Reason, signature.ContactInfo, signature.Changes, signature.Certificates.Count, signature.BuildProperties);
                _ = (signature.AuthenticationTime, signature.AuthenticationType);
                foreach (PdfSignatureReference reference in signature.References)
                {
                    _ = (reference.TransformMethod, reference.TransformParameters, reference.Data, reference.DigestMethod);
                }
            }
        }

        if (document.LegalAttestation is { } legal)
        {
            _ = (legal.JavaScriptActions, legal.LaunchActions, legal.UriActions, legal.MovieActions, legal.SoundActions, legal.HideAnnotationActions);
            _ = (legal.GoToRemoteActions, legal.AlternateImages, legal.ExternalStreams, legal.TrueTypeFonts, legal.ExternalReferenceXObjects);
            _ = (legal.ExternalOpiDictionaries, legal.NonEmbeddedFonts, legal.OverprintReferences, legal.HalftoneReferences, legal.TransferFunctionReferences);
            _ = (legal.UndercolorRemovalReferences, legal.BlackGenerationReferences, legal.FlatnessReferences, legal.Annotations, legal.OptionalContent);
            _ = legal.Attestation;
        }
    }

    public static void Cms(ReadOnlySpan<byte> data)
    {
        if (!CmsSignature.TryDecode(data.ToArray(), out CmsSignature cms, out _))
        {
            return;
        }

        if (cms.Content is { } content)
        {
            _ = CmsSignature.TryReadTstInfo(content, out _);
        }

        foreach (byte[] response in cms.OcspResponses)
        {
            OcspResponse(response);
        }

        foreach (byte[] list in cms.Crls)
        {
            Crl(list);
        }

        foreach (byte[] token in cms.TimestampTokens)
        {
            Cms(token);
        }
    }

    public static void OcspResponse(ReadOnlySpan<byte> data) => _ = Signatures.Validation.OcspResponse.TryDecode(data.ToArray(), out _);

    public static void Crl(ReadOnlySpan<byte> data)
    {
        if (RevocationList.TryDecode(data.ToArray(), out RevocationList? list))
        {
            _ = list!.TryFind(data[..Math.Min(data.Length, 8)], out _, out _);
        }
    }
}
