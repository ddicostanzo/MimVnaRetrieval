using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MimVnaRetrieval.Tests;

/// <summary>M-f / L7 / L2: bad settings fail at startup with a clear message; certificate pins accept SHA-256.</summary>
public sealed class OptionsValidationTests
{
    private static ServiceOptions ValidService() => new()
    {
        AllowedSources = { "SRC" }, AllowedStagingAes = { "AE" }, AllowedStagingLists = { "LIST" }, AllowedDestinations = { "DST" }
    };

    [Fact]
    public void Shipped_defaults_with_allow_lists_are_valid()
    {
        Assert.True(new ServiceOptionsValidator().Validate(null, ValidService()).Succeeded);
        Assert.True(new MimApiOptionsValidator().Validate(null, new MimApiOptions()).Succeeded);
    }

    [Theory]
    [InlineData(nameof(ServiceOptions.MaxConcurrentRetrievals))]
    [InlineData(nameof(ServiceOptions.MaxConcurrentCopies))]
    [InlineData(nameof(ServiceOptions.FilePollSeconds))]
    [InlineData(nameof(ServiceOptions.EnginePollSeconds))]
    [InlineData(nameof(ServiceOptions.MaxSubmitAttempts))]
    [InlineData(nameof(ServiceOptions.MaxSeriesPerCopyRequest))]
    public void Zero_for_a_count_or_interval_is_rejected(string property)
    {
        var opt = ValidService();
        typeof(ServiceOptions).GetProperty(property)!.SetValue(opt, 0);

        var result = new ServiceOptionsValidator().Validate(null, opt);
        Assert.True(result.Failed);
        Assert.Contains(property, result.FailureMessage);
    }

    [Fact]
    public void Empty_allow_lists_are_rejected()
    {
        var result = new ServiceOptionsValidator().Validate(null, new ServiceOptions());
        Assert.True(result.Failed);
        Assert.Contains(nameof(ServiceOptions.AllowedDestinations), result.FailureMessage);
    }

    [Fact]
    public void Http_timeout_must_exceed_the_request_timeout()
    {
        var result = new MimApiOptionsValidator().Validate(null, new MimApiOptions { RequestTimeoutSeconds = 240, HttpTimeoutSeconds = 240 });
        Assert.True(result.Failed);
        Assert.Contains(nameof(MimApiOptions.HttpTimeoutSeconds), result.FailureMessage);
    }

    [Theory]
    [InlineData("not-hex")]
    [InlineData("ABCDEF")]
    public void A_malformed_thumbprint_is_rejected(string thumbprint)
    {
        Assert.True(new MimApiOptionsValidator().Validate(null, new MimApiOptions { TrustedCertificateThumbprint = thumbprint }).Failed);
    }

    [Fact]
    public void Certificate_pin_matches_sha1_and_sha256_thumbprints()
    {
        using var key = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

        Assert.True(CertificatePin.Matches(cert, cert.GetCertHashString()));
        Assert.True(CertificatePin.Matches(cert, cert.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()));
        Assert.True(CertificatePin.Matches(cert, string.Join(":", cert.GetCertHashString(HashAlgorithmName.SHA256).Chunk(2).Select(c => new string(c)))));
        Assert.False(CertificatePin.Matches(cert, new string('0', 64)));
        Assert.False(CertificatePin.Matches(cert, ""));
    }
}
