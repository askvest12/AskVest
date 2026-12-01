using AskVest.SharedKernel;

namespace AskVest.Modules.Catalog.Contracts;

/// <summary>
/// The only catalog surface other modules may use. Lookups are read-only;
/// catalog content changes exclusively through reviewed data file imports.
/// </summary>
public interface ICatalog
{
    Task<CatalogToken?> FindTokenAsync(Guid tokenId, CancellationToken cancellationToken = default);

    Task<CatalogToken?> FindTokenByAssetCodeAsync(string assetCode, CancellationToken cancellationToken = default);

    Task<CatalogInstrument?> FindInstrumentAsync(string instrumentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Batch lookup by id for surfaces that already know the ids, including
    /// delisted instruments that the active listing excludes.
    /// </summary>
    Task<IReadOnlyList<CatalogInstrument>> ListInstrumentsAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogToken>> ListTokensForInstrumentAsync(string instrumentId, CancellationToken cancellationToken = default);

    Task<CatalogTokenDisclosure?> FindTokenDisclosureAsync(Guid tokenId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogInstrument>> ListActiveInstrumentsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlySet<string>> ListTokenizedInstrumentIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Disclosure facts for a batch of instruments, keyed by instrument id.
    /// Every requested id appears; non-tokenized instruments report
    /// Tokenized false with null issuer fields. Used by holdings and
    /// instrument surfaces that must show the tokenized notice.
    /// </summary>
    Task<IReadOnlyDictionary<string, CatalogInstrumentDisclosure>> ListInstrumentDisclosuresAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogToken>> ListListedTokensForChainAsync(string chainId, CancellationToken cancellationToken = default);

    Task<CatalogChain?> FindChainAsync(string chainId, CancellationToken cancellationToken = default);

    Task<Result<string>> ValidateAddressAsync(string chainId, string address, CancellationToken cancellationToken = default);

    Task<TokenAvailability?> GetAvailabilityAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken = default);
}
