using AskVest.Modules.Catalog.Chains;
using AskVest.Modules.Catalog.Chains.Stellar;
using AskVest.SharedKernel;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Catalog;

public sealed class StellarChainFamilyHandlerTests
{
    private readonly StellarChainFamilyHandler _handler = new();

    // Deterministic strkey generated from payload bytes 1..32, version 6<<3.
    private const string ValidAddress = "GAAQEAYEAUDAOCAJBIFQYDIOB4IBCEQTCQKRMFYYDENBWHA5DYPSABOV";
    private const string ChainId = "stellar:testnet";

    [Fact]
    public void Family_Is_Stellar()
    {
        _handler.Family.ShouldBe("stellar");
    }

    [Theory]
    [InlineData("stellar:pubnet")]
    [InlineData("stellar:testnet")]
    [InlineData("stellar:futurenet")]
    public void Valid_Stellar_Chain_Ids_Are_Accepted(string chainId)
    {
        _handler.IsValidChainId(chainId).ShouldBeTrue();
    }

    [Theory]
    [InlineData("stellar:")]
    [InlineData("stellar:mainnet")]
    [InlineData("stellar:testnet:extra")]
    [InlineData("eip155:1")]
    [InlineData("")]
    public void Invalid_Chain_Ids_Are_Rejected(string chainId)
    {
        _handler.IsValidChainId(chainId).ShouldBeFalse();
    }

    [Fact]
    public void Valid_Strkey_Address_Is_Accepted_And_Canonical()
    {
        var result = _handler.CanonicalizeAddress(ChainId, ValidAddress);
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(ValidAddress);
    }

    [Fact]
    public void Tampered_Checksum_Is_Rejected()
    {
        var tampered = ValidAddress[..^1] + (ValidAddress[^1] == 'A' ? 'B' : 'A');
        var result = _handler.CanonicalizeAddress(ChainId, tampered);
        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(ErrorCodes.CatalogAddressInvalid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("G")]
    [InlineData("0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed")]
    [InlineData("gaaqeayeaudaoacjbifqydiob4ibceqtcqkrmfyydenbwha5dypsabov")]
    [InlineData("GAAQEAYEAUDAOCAJBIFQYDIOB4IBCEQTCQKRMFYYDENBWHA5DYPSABO1")]
    public void Malformed_Addresses_Are_Rejected(string address)
    {
        var result = _handler.CanonicalizeAddress(ChainId, address);
        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(ErrorCodes.CatalogAddressInvalid);
    }

    [Fact]
    public void Invalid_Chain_Id_Fails_Address_Validation()
    {
        var result = _handler.CanonicalizeAddress("eip155:1", ValidAddress);
        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(ErrorCodes.CatalogAddressInvalid);
    }

    [Fact]
    public void Asset_Id_Is_Caip19()
    {
        var assetId = _handler.BuildAssetId("stellar:pubnet", "Classic", ValidAddress);
        assetId.ShouldBe($"stellar:pubnet/classic:{ValidAddress}");
    }

    [Fact]
    public void Explorer_Link_Substitutes_Address_And_Network()
    {
        var link = _handler.BuildExplorerLink(
            ChainId, ValidAddress, "https://stellar.expert/explorer/{network}/account/{address}");
        link.ShouldBe($"https://stellar.expert/explorer/testnet/account/{ValidAddress}");
    }

    [Fact]
    public void Registry_Resolves_Stellar_And_Rejects_Unknown_Families()
    {
        var registry = new ChainFamilyRegistry([_handler]);
        registry.TryGet("stellar", out var handler).ShouldBeTrue();
        handler.ShouldBeSameAs(_handler);
        registry.TryGet("evm", out var missing).ShouldBeFalse();
        missing.ShouldBeNull();
    }
}
