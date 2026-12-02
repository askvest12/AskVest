using AskVest.Modules.Wallets.Configuration;
using AskVest.Modules.Wallets.Services;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Wallets;

public sealed class CryptoDepositCatalogTests
{
    private static CryptoDepositCatalog Catalog(CryptoDepositOptions options)
        => new(Microsoft.Extensions.Options.Options.Create(options));

    private static CryptoDepositOptions BuildOptions()
    {
        var options = new CryptoDepositOptions { CashAssetCode = "USD" };
        var tkn = new CryptoDepositAssetOption
        {
            Symbol = "TKN",
            Name = "Test Coin",
            PriceUsd = 2.5m,
            UsdRate = 2.5m,
            UsdRateSource = "config",
        };
        tkn.Networks.Add(new CryptoDepositNetworkOption
        {
            ChainId = "eip155:1",
            Contract = "native",
            MinDeposit = 1m,
        });
        var usdt = new CryptoDepositAssetOption
        {
            Symbol = "USDT",
            Name = "Tether",
            PriceUsd = 1m,
            IsStablecoin = true,
            UsdRate = 1m,
        };
        usdt.Networks.Add(new CryptoDepositNetworkOption
        {
            ChainId = "eip155:1",
            Contract = "0xusdt",
            MinDeposit = 5m,
        });
        var unpriced = new CryptoDepositAssetOption
        {
            Symbol = "PRC",
            Name = "Priceless",
            PriceUsd = 1m,
        };
        unpriced.Networks.Add(new CryptoDepositNetworkOption
        {
            ChainId = "eip155:1",
            Contract = "0xprc",
        });
        options.Assets.Add(tkn);
        options.Assets.Add(usdt);
        options.Assets.Add(unpriced);
        return options;
    }

    [Fact]
    public void Resolve_Finds_Configured_Pair()
    {
        var catalog = Catalog(BuildOptions());
        catalog.TryResolve("eip155:1", "0xusdt", out var network, out var asset).ShouldBeTrue();
        asset!.Symbol.ShouldBe("USDT");
        network!.MinDeposit.ShouldBe(5m);
    }

    [Fact]
    public void Resolve_Rejects_Unknown_Pair()
    {
        var catalog = Catalog(BuildOptions());
        catalog.TryResolve("eip155:1", "0xunknown", out var network, out var asset).ShouldBeFalse();
        network.ShouldBeNull();
        asset.ShouldBeNull();
    }

    [Fact]
    public void Volatile_Asset_Converts_At_Configured_Rate()
    {
        var catalog = Catalog(BuildOptions());
        var asset = catalog.FindAsset("TKN")!;
        var (usd, rate, source, hold) = catalog.Convert(asset, 10m);
        usd.ShouldBe(25m);
        rate.ShouldBe(2.5m);
        source.ShouldBe("config");
        hold.ShouldBeNull();
    }

    [Fact]
    public void Stablecoin_At_Par_Credits_One_To_One()
    {
        var catalog = Catalog(BuildOptions());
        var asset = catalog.FindAsset("USDT")!;
        var (usd, rate, _, hold) = catalog.Convert(asset, 10m);
        usd.ShouldBe(10m);
        rate.ShouldBe(1m);
        hold.ShouldBeNull();
    }

    [Fact]
    public void Stablecoin_Within_Tolerance_Still_Credits_At_Par()
    {
        var catalog = Catalog(BuildOptions());
        catalog.SetRateOverride("USDT", 1.015m);
        var asset = catalog.FindAsset("USDT")!;
        var (usd, _, _, hold) = catalog.Convert(asset, 10m);
        usd.ShouldBe(10m);
        hold.ShouldBeNull();
    }

    [Fact]
    public void Stablecoin_Off_Peg_Is_Held()
    {
        var catalog = Catalog(BuildOptions());
        catalog.SetRateOverride("USDT", 0.9m);
        var asset = catalog.FindAsset("USDT")!;
        var (usd, rate, source, hold) = catalog.Convert(asset, 10m);
        usd.ShouldBeNull();
        rate.ShouldBe(0.9m);
        source.ShouldBe("override");
        hold.ShouldBe("rate_off_peg");
    }

    [Fact]
    public void Unpriced_Asset_Is_Held()
    {
        var catalog = Catalog(BuildOptions());
        var asset = catalog.FindAsset("PRC")!;
        var (usd, _, _, hold) = catalog.Convert(asset, 10m);
        usd.ShouldBeNull();
        hold.ShouldBe("rate_unavailable");
    }

    [Fact]
    public void Override_Can_Be_Cleared()
    {
        var catalog = Catalog(BuildOptions());
        catalog.SetRateOverride("TKN", 9m);
        catalog.SetRateOverride("TKN", null);
        var asset = catalog.FindAsset("TKN")!;
        catalog.Convert(asset, 1m).UsdAmount.ShouldBe(2.5m);
    }
}
