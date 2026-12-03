# Office listing counts (2026-12-03)

The number of active listings shown for an office (directory card, public office page, admin list, "most
listings" ordering and the directory's deal filters) has ONE definition:
`HudhudNestApi.Infrastructure/Agencies/OfficeListingRules.cs`.

| Kind | Counted when | Attributed to |
|---|---|---|
| Sale / rent | `Property.OnMarket` (published, Available or Reserved, inside its window; soft-deleted and taken-down rows are excluded) | `Property.AgencyId` |
| Short stay | `IsPublished` (soft delete and administrative take-down both unpublish) | `ShortStayListing.AgencyId` |
| Investment | project `Published` and its property not taken down / not deleted (the public list's rule) | `InvestmentProject.OfferingAgencyId` |

Every listing is counted once. A property offered for sale AND rent is one listing (`saleAndRent`). An
investment project is a separate public listing from the property it is built on, so a property that is on the
market and also the asset of a published project appears in both buckets.

API shape: `activeListingCount` (total, unchanged) plus `listingCounts { sale, rent, saleAndRent, shortStay,
investment, total }` on the directory card and the public office page. `GET /api/investments/projects?agencyId=`
lists the projects counted in `investment`.

Not the same thing: the plan quota (`ActiveListingCounter`) counts occupied seats of an owner (drafts and
unpublished listings included). The two numbers are expected to differ.

Tests: `tests/HudhudNestApi.Integration.Tests/Agencies/OfficeListingCountsApiTests.cs`.
