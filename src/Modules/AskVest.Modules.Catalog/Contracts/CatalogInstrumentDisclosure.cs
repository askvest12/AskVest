namespace AskVest.Modules.Catalog.Contracts;

/// <summary>
/// The disclosure surface for one instrument: whether it is tokenized,
/// which issuer backs it, the issuer's legal document links and the token
/// disclosure document link. Consumers use IssuerId to compose the
/// issuer-terms consent document type (issuer_terms:{issuerId}) and
/// DisclosureDocumentLink for the tokenized-product notice.
/// </summary>
public sealed record CatalogInstrumentDisclosure(
    bool Tokenized,
    string? IssuerId,
    string? IssuerLegalName,
    IReadOnlyList<string> IssuerLegalDocumentLinks,
    string? DisclosureDocumentLink);
