using AskVest.Modules.Catalog.Chains.Svm;
using AskVest.SharedKernel;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Catalog;

public sealed class SvmChainFamilyHandlerTests
{
    private readonly SvmChainFamilyHandler _handler = new();

    // 32 zero bytes encode to 32 '1' characters; a real ed25519 pubkey
    // decodes to exactly 32 bytes.
    private const string ValidAddress = "11111111111111111111111111111111";
    private const string WalletAddress = "Vote111111111111111111111111111111111111111";
    private const string ChainId = "solana:devnet";

    [Fact]
    public void Family_Is_Svm()
    {
        _handler.Family.ShouldBe("svm");
    }

    [Theory]
    [InlineData("solana:mainnet-beta")]
    [InlineData("solana:devnet")]
    [InlineData("solana:testnet")]
    public void Valid_Solana_Chain_Ids_Are_Accepted(string chainId)
    {
        _handler.IsValidChainId(chainId).ShouldBeTrue();
    }

    [Theory]
    [InlineData("solana:")]
    [InlineData("solana:localhost")]
    [InlineData("solana:devnet:extra")]
    [InlineData("eip155:1")]
    [InlineData("")]
    public void Invalid_Chain_Ids_Are_Rejected(string chainId)
    {
        _handler.IsValidChainId(chainId).ShouldBeFalse();
    }

    [Theory]
    [InlineData(ValidAddress)]
    [InlineData(WalletAddress)]
    public void Valid_Base58_Addresses_Are_Accepted_And_Canonical(string address)
    {
        var result = _handler.CanonicalizeAddress(ChainId, address);
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(address);
    }

    [Theory]
    // Too short to be a 32 byte key.
    [InlineData("abc")]
    // Base58 excludes 0, O, I and l.
    [InlineData("0OIl111111111111111111111111111111111111")]
    // Valid alphabet but 45 leading zero bytes is not a 32 byte key.
    [InlineData("111111111111111111111111111111111111111111111")]
    public void Invalid_Addresses_Are_Rejected(string address)
    {
        var result = _handler.CanonicalizeAddress(ChainId, address);
        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(ErrorCodes.CatalogAddressInvalid);
    }

    [Fact]
    public void Address_On_Wrong_Chain_Is_Rejected()
    {
        var result = _handler.CanonicalizeAddress("eip155:1", ValidAddress);
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Asset_Id_Uses_Caip19_Shape()
    {
        _handler.BuildAssetId(ChainId, "spl-token", WalletAddress)
            .ShouldBe($"{ChainId}/spl-token:{WalletAddress}");
        _handler.BuildAssetId(ChainId, "SPL-Token", WalletAddress)
            .ShouldBe($"{ChainId}/spl-token:{WalletAddress}");
    }

    [Fact]
    public void Explorer_Link_Substitutes_Address_And_Network()
    {
        var link = _handler.BuildExplorerLink(
            ChainId, WalletAddress, "https://explorer.solana.com/address/{address}?cluster={network}");
        link.ShouldBe($"https://explorer.solana.com/address/{WalletAddress}?cluster=devnet");
    }
}
