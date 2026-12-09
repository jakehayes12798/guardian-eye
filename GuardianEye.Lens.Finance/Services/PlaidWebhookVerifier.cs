using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Finance.Interfaces;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>
/// Checks a Plaid webhook is really Plaid's: the <c>Plaid-Verification</c> header is an ES256 JWT whose <c>request_body_sha256</c>
/// claim must match the body and whose <c>iat</c> must be recent. Anything else is rejected, so an anonymous caller cannot trigger a sync.
/// </summary>
public sealed class PlaidWebhookVerifier(IFinanceSource source, TimeProvider? clock = null)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<bool> VerifyAsync(string? jwt, string body, CancellationToken ct)
    {
        try
        {
            var parts = jwt?.Split('.');
            if (parts is not { Length: 3 })
                return false;
            using var header = JsonDocument.Parse(Base64Url(parts[0]));
            if (header.RootElement.GetProperty("alg").GetString() != "ES256")
                return false;
            var keyId = header.RootElement.GetProperty("kid").GetString();
            if (string.IsNullOrEmpty(keyId))
                return false;

            var key = await source.GetWebhookKeyAsync(keyId, ct);
            using var ecdsa = ECDsa.Create(
                new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Base64Url(key.X), Y = Base64Url(key.Y) },
                }
            );
            var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            if (
                !ecdsa.VerifyData(
                    signed,
                    Base64Url(parts[2]),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation
                )
            )
                return false;

            using var claims = JsonDocument.Parse(Base64Url(parts[1]));
            var issuedAt = DateTimeOffset.FromUnixTimeSeconds(
                claims.RootElement.GetProperty("iat").GetInt64()
            );
            if (_clock.GetUtcNow() - issuedAt > MaxAge)
                return false;
            var expected = claims.RootElement.GetProperty("request_body_sha256").GetString();
            var actual = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))
                .ToLowerInvariant();
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expected ?? ""),
                Encoding.ASCII.GetBytes(actual)
            );
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or KeyNotFoundException
                        or FormatException
                        or CryptographicException
                        or InvalidOperationException
                        or HttpRequestException
            )
        {
            return false;
        }
    }

    private static byte[] Base64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
