using AskVest.SharedKernel;

namespace AskVest.Modules.Catalog.Chains.Stellar;

/// <summary>
/// Stellar chain family: strkey account addresses (G...) on pubnet, testnet
/// and futurenet. Canonical form is the uppercase strkey with a verified
/// CRC16-XModem checksum.
/// </summary>
internal sealed class StellarChainFamilyHandler : IChainFamilyHandler
{
    private const string Prefix = "stellar:";
    private const int StrkeyLength = 56;
    private const int DecodedLength = 35;
    private const int VersionOffset = 0;
    private const int ChecksumOffset = 33;
    private const byte AccountVersion = 6 << 3;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    private static readonly HashSet<string> _networks = new(StringComparer.Ordinal)
    {
        "pubnet", "testnet", "futurenet",
    };

    public string Family => "stellar";

    public bool IsValidChainId(string chainId)
        => chainId.StartsWith(Prefix, StringComparison.Ordinal)
            && _networks.Contains(chainId[Prefix.Length..]);

    public Result<string> CanonicalizeAddress(string chainId, string address)
    {
        if (!IsValidChainId(chainId))
        {
            return InvalidAddress();
        }

        if (address.Length != StrkeyLength
            || address.Any(c => !Alphabet.Contains(c)))
        {
            return InvalidAddress();
        }

        var decoded = Decode(address);
        if (decoded is null
            || decoded[VersionOffset] != AccountVersion
            || !ChecksumValid(decoded))
        {
            return InvalidAddress();
        }

        return Result<string>.Success(address);
    }

    public string BuildAssetId(string chainId, string standard, string canonicalAddress)
    {
        var normalizedStandard = standard.Equals("classic", StringComparison.OrdinalIgnoreCase)
            ? "classic"
            : standard.ToLowerInvariant();
        return $"{chainId}/{normalizedStandard}:{canonicalAddress}";
    }

    public string BuildExplorerLink(string chainId, string canonicalAddress, string explorerLinkTemplate)
        => explorerLinkTemplate
            .Replace("{address}", canonicalAddress, StringComparison.Ordinal)
            .Replace("{network}", chainId[Prefix.Length..], StringComparison.Ordinal);

    private static byte[]? Decode(string strkey)
    {
        var buffer = new int[8];
        var bufferBits = 0;
        var output = new List<byte>(DecodedLength);
        foreach (var c in strkey)
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0)
            {
                return null;
            }

            buffer[bufferBits] = value;
            bufferBits++;
            if (bufferBits == 8)
            {
                var b1 = (buffer[0] << 3) | (buffer[1] >> 2);
                var b2 = (buffer[1] << 6) | (buffer[2] << 1) | (buffer[3] >> 4);
                var b3 = (buffer[3] << 4) | (buffer[4] >> 1);
                var b4 = (buffer[4] << 7) | (buffer[5] << 2) | (buffer[6] >> 3);
                var b5 = (buffer[6] << 5) | buffer[7];
                output.Add((byte)b1);
                output.Add((byte)b2);
                output.Add((byte)b3);
                output.Add((byte)b4);
                output.Add((byte)b5);
                bufferBits = 0;
                Array.Clear(buffer, 0, buffer.Length);
            }
        }

        return output.Count == DecodedLength ? [.. output] : null;
    }

    private static bool ChecksumValid(byte[] decoded)
    {
        var expected = Crc16XModem(decoded.AsSpan(0, ChecksumOffset));
        var actual = (ushort)(decoded[ChecksumOffset] | (decoded[ChecksumOffset + 1] << 8));
        return expected == actual;
    }

    private static ushort Crc16XModem(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    private static Result<string> InvalidAddress()
        => Result.Failure<string>(new Error(
            ErrorCodes.CatalogAddressInvalid,
            "The address is not valid for this chain.",
            ErrorType.BusinessRule));
}
