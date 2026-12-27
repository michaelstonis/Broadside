using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;

namespace Broadside.Tests.Signatures;

/// <summary>
/// Certificates with private keys, shared by tests. On macOS .NET pairs a certificate with its key through a temporary keychain, and one
/// system process serves nearly all of that one request at a time, so tests that each made their own waited for one another. The n-th
/// request for a kind of certificate within a test gets the n-th shared certificate of that kind, so no test gets the same one twice.
/// </summary>
internal static class CertificatePool
{
    private static readonly ConcurrentDictionary<string, Lazy<X509Certificate2>> Certificates = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, StrongBox<int>> Requests = new(StringComparer.Ordinal);

    static CertificatePool() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        // The temporary keychain file goes away once every copy of its certificate is disposed; process exit alone leaves it behind.
        foreach (Lazy<X509Certificate2> certificate in Certificates.Values.Where(certificate => certificate.IsValueCreated))
        {
            certificate.Value.Dispose();
        }
    };

    /// <summary>
    /// A certificate of the kind <paramref name="kind"/>, which names everything that goes into it, made by <paramref name="create"/> when
    /// no earlier test needed it, and always when no test is running. The caller owns the copy it gets and may dispose it.
    /// </summary>
    public static X509Certificate2 Get(string kind, Func<X509Certificate2> create)
    {
        if (TestContext.Current.Test?.UniqueID is not { } test)
        {
            return create();
        }

        int request = Interlocked.Increment(ref Requests.GetOrAdd($"{test} {kind}", _ => new StrongBox<int>()).Value);
        string key = $"{request} {kind}";
        Lazy<X509Certificate2> certificate = Certificates.GetOrAdd(key, _ => new Lazy<X509Certificate2>(create));
        try
        {
            return new X509Certificate2(certificate.Value);
        }
        catch
        {
            // A Lazy keeps its exception: without this, one failure would fail every later test that asks for this certificate.
            Certificates.TryRemove(KeyValuePair.Create(key, certificate));
            throw;
        }
    }
}
