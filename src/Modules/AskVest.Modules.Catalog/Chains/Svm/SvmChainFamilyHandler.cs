using System.Globalization;
using AskVest.SharedKernel;

namespace AskVest.Modules.Catalog.Chains.Svm;

/// <summary>
/// Solana chain family: base58-encoded 32 byte ed25519 public keys. The
/// canonical form is the base58 string itself; Solana addresses are
/// case-sensitive and carry no checksum beyond their encoding.
/// </summary>
internal sealed class SvmChainFamilyHandler : IChainFamilyHandler
{
    private const string Prefix = "solana:";
    private const int DecodedLength = 32;
    private const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";

    private static readonly HashSet<string> _networks = new(StringComparer.Ordinal)
    {
        "mainnet-beta", "devnet", "testnet",
    };

    public string Family => "svm";

    public bool IsValidChainId(string chainId)
        => chainId.StartsWith(Prefix, StringComparison.Ordinal)
            && _networks.Contains(chainId[Prefix.Length..]);

    public Result<string> CanonicalizeAddress(string chainId, string address)
    {
        if (!IsValidChainId(chainId) || !TryDecode(address, out var decoded) || decoded.Length != DecodedLength)
        {
            return InvalidAddress();
        }

        return Result<string>.Success(address);
    }

    public string BuildAssetId(string chainId, string standard, string canonicalAddress)
    {
        var normalizedStandard = standard.Equals("spl-token", StringComparison.OrdinalIgnoreCase)
            ? "spl-token"
            : standard.ToLowerInvariant();
        return $"{chainId}/{normalizedStandard}:{canonicalAddress}";
    }

    public string BuildExplorerLink(string chainId, string canonicalAddress, string explorerLinkTemplate)
        => explorerLinkTemplate
            .Replace("{address}", canonicalAddress, StringComparison.Ordinal)
            .Replace("{network}", chainId[Prefix.Length..], StringComparison.Ordinal);

    private static bool TryDecode(string address, out byte[] decoded)
    {
        decoded = [];
        if (address.Length is < 32 or > 44)
        {
            return false;
        }

        var bytes = new List<byte>(address.Length);
        foreach (var c in address)
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0)
            {
                return false;
            }

            // base58 little-endian accumulation, 256 base per byte.
            var carry = value;
            for (var i = 0; i < bytes.Count; i++)
            {
                carry += bytes[i] * 58;
                bytes[i] = (byte)(carry & 0xFF);
                carry >>= 8;
            }

            while (carry > 0)
            {
                bytes.Add((byte)(carry & 0xFF));
                carry >>= 8;
            }
        }

        var leading = address.TakeWhile(c => c == '1').Count();
        for (var i = 0; i < leading; i++)
        {
            bytes.Add(0);
        }

        bytes.Reverse();
        decoded = [.. bytes];
        return true;
    }

    private static Result<string> InvalidAddress()
        => Result.Failure<string>(new Error(
            ErrorCodes.CatalogAddressInvalid,
            "The address is not valid for this chain.",
            ErrorType.BusinessRule));
}
