# DATABASE_SCHEMA_MAP

خريطة المخطط كما يبنيه الكود اليوم: `master` cd59509، 114 ترحيلًا، PostgreSQL 16 + PostGIS 3.4 محليًا (الإنتاج PostgreSQL 17 على Supabase). أُنتج آليًا من `pg_catalog` بعد تشغيل الـ Migrator على قاعدة فارغة، فهو مخطط **الكود**، لا مخطط الإنتاج: الإنتاج متأخر بنحو 35 ترحيلًا (انظر DATABASE_DISCOVERY_AND_AUDIT.md، القسم 3).

الرموز: `NN` = NOT NULL، `GEN` = عمود مولّد، `(RESTRICT)` وما شابه = سلوك الحذف للمفتاح الأجنبي. الفهارس تُذكر بدون المفتاح الأساسي.

## الفهرس حسب المجال

- **الهوية والحسابات** (15): `ConsentRecords`, `DataProtectionKeys`, `DeviceTokens`, `LegalHolds`, `NotificationPreferences`, `PhoneOtpChallenges`, `RefreshTokens`, `RoleClaims`, `Roles`, `UserAccounts`, `UserClaims`, `UserLogins`, `UserRoles`, `UserTokens`, `Users`
- **الإعلانات العقارية** (20): `Amenities`, `AreaPriceStats`, `Favorites`, `ListingReportEvents`, `ListingReports`, `ListingTranslations`, `ListingViewCounters`, `ListingViewEvents`, `Properties`, `PropertyAmenities`, `PropertyAttributionEvents`, `PropertyImages`, `PropertyPriceHistories`, `PropertyReviews`, `PropertySearchRequests`, `PropertyShareEvents`, `PropertyTypes`, `SavedSearches`, `SearchRequestMatches`, `TranslationMonthlyUsages`
- **المواقع الجغرافية** (10): `Districts`, `Governorates`, `LocationAliases`, `LocationChanges`, `LocationImportBatches`, `LocationPolicySettings`, `LocationRequests`, `LocationSuggestions`, `Locations`, `Neighborhoods`
- **المكاتب العقارية** (7): `Agencies`, `AgencyBranches`, `AgencyInvitations`, `AgencyProfileDailyStats`, `AgencyProfileEvents`, `AgencyRatings`, `AgencyVerificationEvents`
- **الإقامة القصيرة** (12): `AccommodationTypes`, `AccommodationUnits`, `HostVerificationRecords`, `ShortStayBookings`, `ShortStayListingAmenities`, `ShortStayListingPhotos`, `ShortStayListings`, `ShortStayMinimumStayRules`, `ShortStayPricingRules`, `ShortStayReviews`, `ShortStayRoomTypes`, `UnitBookingRanges`
- **الخطط والمدفوعات والمعاملات** (16): `Currencies`, `Offers`, `PaymentAuditLogs`, `PaymentEntitlements`, `PaymentInvoices`, `PaymentNumberCounters`, `PaymentOrders`, `PaymentOutbox`, `PaymentProviderSettings`, `PaymentRefunds`, `PaymentSubscriptions`, `PaymentTransactions`, `PaymentWebhookEvents`, `PlanRequests`, `Plans`, `Transactions`
- **الخدمات والتقييم العقاري** (13): `ServiceOfferings`, `ServiceProviderApplications`, `ServiceProviderEvents`, `ServiceProviders`, `ServiceRequestDocuments`, `ServiceRequestMessages`, `ServiceRequestStatusHistories`, `ServiceRequests`, `ServiceReviews`, `ValuationContactConsents`, `ValuationInquiries`, `ValuationOfficeInvitations`, `ValuationOfficeResponses`
- **التفاعل والرسائل والإشعارات** (5): `ContactMessages`, `Messages`, `Notifications`, `UserRatings`, `VisitRequests`
- **الاستثمار** (7): `InvestmentDocuments`, `InvestmentInterests`, `InvestmentProjectFinancials`, `InvestmentProjects`, `InvestmentRiskAssessments`, `InvestmentUpdates`, `InvestmentWatchlistItems`
- **التسويق والنمو والتوزيع الاجتماعي** (17): `DistributionRules`, `DistributionRuns`, `GrowthEvents`, `Leads`, `MarketingEvents`, `NewsletterConsentEvents`, `NewsletterSubscriptions`, `ReferralCodes`, `Referrals`, `SocialAccounts`, `SocialChannels`, `SocialMediaAssets`, `SocialPostContents`, `SocialPublicationDeadLetters`, `SocialPublicationStatusHistories`, `SocialPublications`, `SurveyResponses`
- **الذكاء الاصطناعي** (3): `AiConversations`, `AiMessages`, `AiUsageDays`
- **التشغيل والتدقيق** (3): `AppReleases`, `AuditLogs`, `__EFMigrationsHistory`

## الهوية والحسابات

### ConsentRecords

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `PolicyType varchar(32) NN`; `PolicyVersion varchar(64) NN`; `ConsentedAtUtc timestamp NN`; `Source varchar(16) NN`; `WithdrawnAtUtc timestamp`; `Language varchar(8)`; `Method varchar(32)`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_ConsentRecords_ConsentedAtUtc: USING btree ("ConsentedAtUtc")`; `IX_ConsentRecords_UserId_PolicyType: USING btree ("UserId", "PolicyType")`

### DataProtectionKeys

- **PK:** PRIMARY KEY ("Id") · أعمدة: 3 · CHECK/EXCLUDE: 0 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `FriendlyName text`; `Xml text`

### DeviceTokens

- **PK:** PRIMARY KEY ("Id") · أعمدة: 6 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `Token varchar(512) NN`; `Platform varchar(16) NN`; `CreatedAt timestamp NN`; `LastSeenAt timestamp NN`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_DeviceTokens_Token: USING btree ("Token")`; `IX_DeviceTokens_UserId: USING btree ("UserId")`

### LegalHolds

- **PK:** PRIMARY KEY ("Id") · أعمدة: 7 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserAccountId uuid NN`; `Reason varchar(500) NN`; `PlacedByUserId uuid NN`; `PlacedAtUtc timestamp NN`; `ReleasedByUserId uuid`; `ReleasedAtUtc timestamp`
- **مفاتيح أجنبية صادرة:** UserAccountId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_LegalHolds_UserAccountId_ReleasedAtUtc: USING btree ("UserAccountId", "ReleasedAtUtc")`

### NotificationPreferences

- **PK:** PRIMARY KEY ("UserId") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `UserId uuid NN`; `MutedCategories text[] NN`; `PushMutedCategories text[] NN`; `PushPreview int4 NN`; `QuietStartMinute int4`; `QuietEndMinute int4`; `TimeZoneId varchar(64)`; `UpdatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (CASCADE)

### PhoneOtpChallenges

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserId uuid`; `NormalizedPhoneNumber varchar(1024) NN`; `CodeHash varchar(128) NN`; `Purpose int4 NN`; `ExpiresAtUtc timestamptz NN`; `AttemptCount int4 NN`; `ConsumedAtUtc timestamptz`; `ReservationId uuid`; `ReservedUntilUtc timestamptz`; `CreatedAtUtc timestamptz NN`; `Channel varchar(20) NN`; `ProviderRequestId varchar(128)`; `PhoneNumberLookupHash varchar(64)`
- **مفاتيح أجنبية صادرة:** UserId → Users (SET NULL)
- **الفهارس:** `IX_PhoneOtpChallenges_ExpiresAtUtc: USING btree ("ExpiresAtUtc")`; `IX_PhoneOtpChallenges_PhoneNumberLookupHash_Purpose_CreatedAtU~: USING btree ("PhoneNumberLookupHash", "Purpose", "CreatedAtUtc")`; `IX_PhoneOtpChallenges_UserId: USING btree ("UserId")`

### RefreshTokens

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `CreatedAt timestamp NN`; `ExpiresAt timestamp NN`; `IsRevoked bool NN`; `RevokedAt timestamp`; `CreatedByIp varchar(64)`; `RevokedByIp varchar(64)`; `UserId uuid NN`; `ReplacedByTokenHash varchar(64)`; `TokenHash varchar(64) NN`; `LastUsedAt timestamp`
- **مفاتيح أجنبية صادرة:** UserId → Users (CASCADE)
- **الفهارس:** `IX_RefreshTokens_TokenHash: USING btree ("TokenHash")`; `IX_RefreshTokens_User_Active_ExpiresAt: USING btree ("UserId", "IsRevoked", "ExpiresAt")`

### RoleClaims

- **PK:** PRIMARY KEY ("Id") · أعمدة: 4 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `RoleId uuid NN`; `ClaimType text`; `ClaimValue text`
- **مفاتيح أجنبية صادرة:** RoleId → Roles (CASCADE)
- **الفهارس:** `IX_RoleClaims_RoleId: USING btree ("RoleId")`

### Roles

- **PK:** PRIMARY KEY ("Id") · أعمدة: 5 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Name varchar(256)`; `NormalizedName varchar(256)`; `ConcurrencyStamp text`; `NameAr text NN`
- **يُشار إليه من:** RoleClaims, UserRoles
- **الفهارس:** `RoleNameIndex: USING btree ("NormalizedName")`

### UserAccounts

- **PK:** PRIMARY KEY ("Id") · أعمدة: 30 · CHECK/EXCLUDE: 0 · فهارس غير PK: 7 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `FirstName varchar(100) NN`; `LastName varchar(100) NN`; `DisplayName varchar(150)`; `TaxNumber varchar(1024)`; `ProfileImageUrl varchar(2048)`; `WhatsAppNumber varchar(1024)`; `PreferredLanguage varchar(10) NN`; `PreferredCurrency bpchar(3) NN`; `CountryCode bpchar(2)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `Bio varchar(2000)`; `ContactInfo varchar(500)`; `ProfileImagePublicId varchar(300)`; `AgencyId uuid`; `AgencyJoinedAt timestamp`; `PlanId uuid`; `PlanSelectedAt timestamp`; `PlanActivationSource varchar(20)`; `PlanCancelledAt timestamp`; `PlanExpiresAt timestamp`; `PlanGrantedByUserId uuid`; `PlanStatus varchar(20) NN`; `IsDeleted bool NN`; `DeletionRequestedAt timestamp`; `DeletionScheduledFor timestamp`; `PreferredCurrencySetAt timestamp`; `PreferredLanguageSetAt timestamp`; `HomeGovernorateId int4`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (SET NULL); HomeGovernorateId → Governorates (SET NULL); Id → Users (RESTRICT); PlanGrantedByUserId → Users (RESTRICT); PlanId → Plans (RESTRICT)
- **يُشار إليه من:** Agencies, AgencyInvitations, AgencyRatings, AgencyVerificationEvents, AiConversations, AuditLogs, ConsentRecords, DeviceTokens, Favorites, GrowthEvents, HostVerificationRecords, InvestmentInterests, InvestmentProjects, InvestmentWatchlistItems, LegalHolds, ListingReports, LocationRequests, LocationSuggestions, Messages, NewsletterSubscriptions, NotificationPreferences, Notifications, PaymentEntitlements, PaymentInvoices, PaymentOrders, PaymentRefunds, PaymentSubscriptions, PlanRequests, Properties, PropertyReviews, PropertySearchRequests, ReferralCodes, Referrals, SavedSearches, SearchRequestMatches, ServiceProviderApplications, ServiceProviders, ServiceRequestMessages, ServiceRequests, ServiceReviews, ShortStayBookings, ShortStayListings, ShortStayReviews, Transactions, UserRatings, ValuationInquiries, VisitRequests
- **الفهارس:** `IX_UserAccounts_AgencyId: USING btree ("AgencyId") WHERE ("AgencyId" IS NOT NULL)`; `IX_UserAccounts_CountryCode: USING btree ("CountryCode")`; `IX_UserAccounts_DeletionScheduledFor_Pending: USING btree ("DeletionScheduledFor") WHERE ("DeletionScheduledFor" IS NOT NULL)`; `IX_UserAccounts_HomeGovernorateId: USING btree ("HomeGovernorateId")`; `IX_UserAccounts_IsDeleted: USING btree ("IsDeleted")`; `IX_UserAccounts_PlanGrantedByUserId: USING btree ("PlanGrantedByUserId")`; `IX_UserAccounts_PlanId: USING btree ("PlanId") WHERE ("PlanId" IS NOT NULL)`

### UserClaims

- **PK:** PRIMARY KEY ("Id") · أعمدة: 4 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `UserId uuid NN`; `ClaimType text`; `ClaimValue text`
- **مفاتيح أجنبية صادرة:** UserId → Users (CASCADE)
- **الفهارس:** `IX_UserClaims_UserId: USING btree ("UserId")`

### UserLogins

- **PK:** PRIMARY KEY ("LoginProvider", "ProviderKey") · أعمدة: 4 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `LoginProvider text NN`; `ProviderKey text NN`; `ProviderDisplayName text`; `UserId uuid NN`
- **مفاتيح أجنبية صادرة:** UserId → Users (CASCADE)
- **الفهارس:** `IX_UserLogins_UserId: USING btree ("UserId")`

### UserRoles

- **PK:** PRIMARY KEY ("UserId", "RoleId") · أعمدة: 2 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `UserId uuid NN`; `RoleId uuid NN`
- **مفاتيح أجنبية صادرة:** RoleId → Roles (CASCADE); UserId → Users (CASCADE)
- **الفهارس:** `IX_UserRoles_RoleId: USING btree ("RoleId")`

### UserTokens

- **PK:** PRIMARY KEY ("UserId", "LoginProvider", "Name") · أعمدة: 4 · CHECK/EXCLUDE: 0 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `UserId uuid NN`; `LoginProvider text NN`; `Name text NN`; `Value text`
- **مفاتيح أجنبية صادرة:** UserId → Users (CASCADE)

### Users

- **PK:** PRIMARY KEY ("Id") · أعمدة: 29 · CHECK/EXCLUDE: 0 · فهارس غير PK: 8 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `UserName varchar(256)`; `NormalizedUserName varchar(256)`; `Email varchar(256)`; `NormalizedEmail varchar(256)`; `EmailConfirmed bool NN`; `PasswordHash text`; `SecurityStamp text`; `ConcurrencyStamp text`; `PhoneNumber varchar(1024)`; `PhoneNumberConfirmed bool NN`; `TwoFactorEnabled bool NN`; `LockoutEnd timestamptz`; `LockoutEnabled bool NN`; `AccessFailedCount int4 NN`; `BanReason text`; `IsBanned bool NN`; `LastLoginAt timestamp`; `PhoneNumberLookupHash varchar(64)`; `LastPhoneVerificationNotificationKey varchar(96)`; `NormalizedPhoneNumber varchar(16)`; `PhoneLastVerifiedAtUtc timestamptz`; `PhoneVerificationDueAtUtc timestamptz`; `PhoneVerificationGraceEndsAtUtc timestamptz`; `PhoneVerificationState varchar(32) NN`
- **يُشار إليه من:** PhoneOtpChallenges, RefreshTokens, UserAccounts, UserClaims, UserLogins, UserRoles, UserTokens
- **الفهارس:** `EmailIndex: USING btree ("NormalizedEmail")`; `IX_Users_Email: USING btree ("Email")`; `IX_Users_Email_Lower: USING btree (lower(("Email")::text))`; `IX_Users_IsDeleted: USING btree ("IsDeleted")`; `IX_Users_NormalizedPhoneNumber: USING btree ("NormalizedPhoneNumber") WHERE ("NormalizedPhoneNumber" IS NOT NULL)`; `IX_Users_PhoneNumberLookupHash: USING btree ("PhoneNumberLookupHash")`; `IX_Users_PhoneVerificationDueAtUtc: USING btree ("PhoneVerificationDueAtUtc")`; `UserNameIndex: USING btree ("NormalizedUserName")`

## الإعلانات العقارية

### Amenities

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Name varchar(100) NN`; `Category varchar(100)`; `IconName varchar(100)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **يُشار إليه من:** PropertyAmenities, ShortStayListingAmenities
- **الفهارس:** `IX_Amenities_Category: USING btree ("Category")`; `IX_Amenities_Name: USING btree ("Name")`

### AreaPriceStats

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 3 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id int8 NN`; `GovernorateId int4 NN`; `DistrictId int4`; `PropertyTypeId int4`; `Kind int4 NN`; `SampleCount int4 NN`; `ExcludedCount int4 NN`; `P25PerSqmUsd numeric(18,2) NN`; `MedianPerSqmUsd numeric(18,2) NN`; `P75PerSqmUsd numeric(18,2) NN`; `Confidence int4 NN`; `OldestListingAt timestamp NN`; `NewestListingAt timestamp NN`; `ComputedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (CASCADE); GovernorateId → Governorates (CASCADE); PropertyTypeId → PropertyTypes (CASCADE)
- **الفهارس:** `IX_AreaPriceStats_DistrictId: USING btree ("DistrictId")`; `IX_AreaPriceStats_GovernorateId_Kind: USING btree ("GovernorateId", "Kind")`; `IX_AreaPriceStats_PropertyTypeId: USING btree ("PropertyTypeId")`

### Favorites

- **PK:** PRIMARY KEY ("UserId", "PropertyId") · أعمدة: 3 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `UserId uuid NN`; `PropertyId uuid NN`; `CreatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE); UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_Favorites_PropertyId: USING btree ("PropertyId")`

### ListingReportEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ReportId uuid NN`; `ActorUserId uuid`; `Type varchar(40) NN`; `FromValue varchar(60)`; `ToValue varchar(60)`; `Note varchar(2000)`; `IsInternal bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ReportId → ListingReports (RESTRICT)
- **الفهارس:** `IX_ListingReportEvents_ReportId_CreatedAt: USING btree ("ReportId", "CreatedAt")`

### ListingReports

- **PK:** PRIMARY KEY ("Id") · أعمدة: 23 · CHECK/EXCLUDE: 3 · فهارس غير PK: 9 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Number int8 NN`; `PropertyId uuid NN`; `ReporterUserId uuid NN`; `ListingOwnerId uuid NN`; `ListingTitleSnapshot varchar(200) NN`; `Reason varchar(40) NN`; `Details varchar(2000)`; `Status varchar(30) NN`; `Priority int2 NN`; `AssignedAdminId uuid`; `InfoRequest varchar(2000)`; `Outcome varchar(40)`; `ResolutionNote varchar(2000)`; `ResolvedByUserId uuid`; `ResolvedAt timestamp`; `FirstReviewedAt timestamp`; `ReopenCount int4 NN`; `ClientRequestId uuid`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** AssignedAdminId → UserAccounts (RESTRICT); PropertyId → Properties (RESTRICT); ReporterUserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** ListingReportEvents
- **الفهارس:** `IX_ListingReports_AssignedAdminId_Status: USING btree ("AssignedAdminId", "Status")`; `IX_ListingReports_ClientRequest: USING btree ("ReporterUserId", "ClientRequestId") WHERE ("ClientRequestId" IS NOT NULL)`; `IX_ListingReports_ListingOwnerId: USING btree ("ListingOwnerId")`; `IX_ListingReports_Number: USING btree ("Number")`; `IX_ListingReports_OpenPerReporterAndListing: USING btree ("ReporterUserId", "PropertyId") WHERE (("IsDeleted" = false) AND (("Status")::text = ANY ((ARRAY['New'::character varying, 'UnderReview'::character varying, 'WaitingForInformation'::character varying, 'ActionRequired'::character varying])::text[])))`; `IX_ListingReports_Priority_CreatedAt: USING btree ("Priority", "CreatedAt")`; `IX_ListingReports_PropertyId_CreatedAt: USING btree ("PropertyId", "CreatedAt")`; `IX_ListingReports_ReporterUserId_CreatedAt: USING btree ("ReporterUserId", "CreatedAt")`; `IX_ListingReports_Status_CreatedAt: USING btree ("Status", "CreatedAt")`

### ListingTranslations

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 6 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid`; `Field int4 NN`; `TargetLanguage varchar(2) NN`; `SourceLanguage varchar(8)`; `SourceHash varchar(64) NN`; `PolicyVersion int4 NN`; `Provider varchar(32) NN`; `Status int4 NN`; `TranslatedText text`; `SourceCharacters int4 NN`; `AttemptCount int4 NN`; `ClaimToken uuid`; `ClaimedUntil timestamp`; `RetryAfter timestamp`; `LastError varchar(32)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `ShortStayListingId uuid`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE); ShortStayListingId → ShortStayListings (CASCADE)
- **الفهارس:** `IX_ListingTranslations_PropertyId_Field_TargetLanguage: USING btree ("PropertyId", "Field", "TargetLanguage") WHERE ("PropertyId" IS NOT NULL)`; `IX_ListingTranslations_ShortStayListingId_Field_TargetLanguage: USING btree ("ShortStayListingId", "Field", "TargetLanguage") WHERE ("ShortStayListingId" IS NOT NULL)`

### ListingViewCounters

- **PK:** PRIMARY KEY ("Kind", "ListingId") · أعمدة: 4 · CHECK/EXCLUDE: 1 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `Kind varchar(16) NN`; `ListingId uuid NN`; `ViewCount int8 NN`; `UpdatedAt timestamp NN`

### ListingViewEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 6 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Kind varchar(16) NN`; `ListingId uuid NN`; `ViewerKeyHash varchar(64) NN`; `Bucket int8 NN`; `ViewedAt timestamp NN`
- **الفهارس:** `IX_ListingViewEvents_Listing_ViewedAt: USING btree ("Kind", "ListingId", "ViewedAt")`; `IX_ListingViewEvents_ViewedAt: USING btree ("ViewedAt")`; `UX_ListingViewEvents_Dedupe: USING btree ("Kind", "ListingId", "ViewerKeyHash", "Bucket")`

### Properties

- **PK:** PRIMARY KEY ("Id") · أعمدة: 99 · CHECK/EXCLUDE: 5 · فهارس غير PK: 36 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Title varchar(200) NN`; `Description varchar(5000) NN`; `Street varchar(300) NN`; `City varchar(150) NN`; `Region varchar(150)`; `CountryCode bpchar(2) NN`; `PostalCode varchar(20)`; `Latitude numeric(9,6)`; `Longitude numeric(9,6)`; `ListingType varchar(20) NN`; `ColdRent numeric(18,4)`; `WarmRent numeric(18,4)`; `PurchasePrice numeric(18,4)`; `AdditionalCosts numeric(18,4)`; `Deposit numeric(18,4)`; `CurrencyCode bpchar(3) NN`; `Rooms int4`; `Area numeric(10,2)`; `Floor int4`; `TotalFloors int4`; `AvailableFrom timestamp`; `HasBalcony bool NN`; `HasElevator bool NN`; `HasParkingSpace bool NN`; `HeatingType varchar(20) NN`; `Status varchar(20) NN`; `Condition varchar(20) NN`; `EnergyEfficiency varchar(20) NN`; `OwnerId uuid NN`; `IsPublished bool NN`; `PublishedAt timestamp`; `ExpiresAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `GeoLocation geography GEN`; `AgentId uuid`; `BuildingNumber varchar(50)`; `DistrictId int4`; `ElectricityHoursPerDay int2`; `FavoritesCount int4 NN`; `FeaturedUntil timestamp`; `FurnishingStatus varchar(30) NN`; `GoogleMapsUrl varchar(1000)`; `GovernorateId int4`; `HasAC bool NN`; `HasElectricity bool NN`; `HasGas bool NN`; `HasGenerator bool NN`; `HasInternet bool NN`; `HasLegalDispute bool NN`; `HasSolarPanels bool NN`; `HasView bool NN`; `HasWater bool NN`; `InternetType varchar(50)`; `IsFeatured bool NN`; `IsVerified bool NN`; `KitchenCount int4`; `LegalDisputeNotes varchar(1000)`; `LegalStatus varchar(50) NN`; `LegalStatusNotes varchar(1000)`; `LivingRoomsCount int4`; `NearestLandmark varchar(300)`; `NeighborhoodId int4`; `ParkingCount int4`; `PropertyTypeId int4`; `VerifiedAt timestamp`; `VerifiedByUserId uuid`; `ViewDescription varchar(300)`; `ViewsCount int4 NN`; `WaterDaysPerWeek int2`; `WaterSource varchar(50)`; `YearBuilt int4`; `ZoningNotes varchar(500)`; `ZoningStatus varchar(30) NN`; `LastConfirmedAvailableAt timestamp`; `NeighborhoodText varchar(150)`; `DistrictText varchar(150)`; `ExpiryWarningSentAt timestamp`; `AgencyId uuid`; `AreaUnit varchar(20) NN`; `RentalDurationType varchar(20)`; `RentalEndDate date`; `RentalStartDate date`; `ClosedAt timestamp`; `ImagesCompactedAt timestamp`; `TakenDownAt timestamp`; `TakenDownByUserId uuid`; `TakenDownReason varchar(500)`; `HideExactLocation bool NN`; `IsPriceNegotiable bool NN`; `LocationId int4`; `SearchText text NN GEN`; `AgencyBranchId uuid`
- **مفاتيح أجنبية صادرة:** AgencyBranchId → AgencyBranches (SET NULL); AgencyId → Agencies (SET NULL); AgentId → UserAccounts (SET NULL); DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); LocationId → Locations (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); OwnerId → UserAccounts (RESTRICT); PropertyTypeId → PropertyTypes (RESTRICT)
- **يُشار إليه من:** DistributionRuns, Favorites, InvestmentProjects, ListingReports, ListingTranslations, LocationRequests, LocationSuggestions, Messages, PaymentEntitlements, PaymentOrders, PropertyAmenities, PropertyAttributionEvents, PropertyImages, PropertyPriceHistories, PropertyReviews, PropertyShareEvents, SearchRequestMatches, ServiceRequests, ShortStayListings, SocialMediaAssets, SocialPublications, Transactions, VisitRequests
- **الفهارس:** `IX_Properties_Active_Search: USING btree ("Status", "IsPublished", "CreatedAt") WHERE (("IsDeleted" = false) AND ("IsPublished" = true))`; `IX_Properties_AgencyBranchId: USING btree ("AgencyBranchId") WHERE ("AgencyBranchId" IS NOT NULL)`; `IX_Properties_AgencyId: USING btree ("AgencyId") WHERE ("AgencyId" IS NOT NULL)`; `IX_Properties_AgentId: USING btree ("AgentId")`; `IX_Properties_City: USING btree ("City")`; `IX_Properties_City_Trigram: USING gin ("City" gin_trgm_ops)`; `IX_Properties_ClosedAt_PendingCompaction: USING btree ("ClosedAt") WHERE (("ClosedAt" IS NOT NULL) AND ("ImagesCompactedAt" IS NULL))`; `IX_Properties_CreatedAt: USING btree ("CreatedAt")`; `IX_Properties_Description_Trigram: USING gin ("Description" gin_trgm_ops)`; `IX_Properties_DistrictId: USING btree ("DistrictId")`; `IX_Properties_ExpiresAt_PendingWarning: USING btree ("ExpiresAt") WHERE ("ExpiryWarningSentAt" IS NULL)`; `IX_Properties_FeaturedUntil_Active: USING btree ("FeaturedUntil") WHERE ("IsFeatured" = true)`; `IX_Properties_FurnishingStatus: USING btree ("FurnishingStatus")`; `IX_Properties_GeoLocation: USING gist ("GeoLocation")`; `IX_Properties_GeoLocation_Published: USING gist ("GeoLocation") WHERE (("IsPublished" = true) AND ("IsDeleted" = false) AND ("GeoLocation" IS NOT NULL))`; `IX_Properties_IsDeleted: USING btree ("IsDeleted")`; `IX_Properties_IsFeatured: USING btree ("IsFeatured")`; `IX_Properties_IsPublished: USING btree ("IsPublished")`; `IX_Properties_IsVerified: USING btree ("IsVerified")`; `IX_Properties_LastConfirmedAvailableAt: USING btree ("LastConfirmedAvailableAt")`; `IX_Properties_LegalStatus: USING btree ("LegalStatus")`; `IX_Properties_ListingType: USING btree ("ListingType")`; `IX_Properties_LocationId: USING btree ("LocationId") WHERE ("LocationId" IS NOT NULL)`; `IX_Properties_Map_LatLng: USING btree ("Latitude", "Longitude") WHERE (("Latitude" IS NOT NULL) AND ("Longitude" IS NOT NULL) AND "IsPublished" AND (NOT "IsDeleted"))`; `IX_Properties_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_Properties_OwnerId: USING btree ("OwnerId")`; `IX_Properties_PropertyTypeId: USING btree ("PropertyTypeId")`; `IX_Properties_PublicList_Count: USING btree ("ExpiresAt") INCLUDE ("IsFeatured", "FeaturedUntil") WHERE ((NOT "IsDeleted") AND "IsPublished" AND (("Status")::text = ANY ((ARRAY['Available'::character varying, 'Reserved'::character varying])::text[])))`; `IX_Properties_Region_Trigram: USING gin ("Region" gin_trgm_ops)`; `IX_Properties_Search: USING btree ("CountryCode", "City", "Status", "IsPublished", "IsDeleted")`; `IX_Properties_SearchText_Trigram: USING gin ("SearchText" gin_trgm_ops)`; `IX_Properties_Status_ExpiresAt: USING btree ("Status", "ExpiresAt")`; `IX_Properties_Syrian_Search: USING btree ("GovernorateId", "PropertyTypeId", "Status", "IsPublished")`; `IX_Properties_TakenDownAt: USING btree ("TakenDownAt") WHERE ("TakenDownAt" IS NOT NULL)`; `IX_Properties_Title_Trigram: USING gin ("Title" gin_trgm_ops)`; `IX_Properties_Visible_ExpiresAt: USING btree ("ExpiresAt") WHERE ((NOT "IsDeleted") AND "IsPublished")`

### PropertyAmenities

- **PK:** PRIMARY KEY ("PropertyId", "AmenityId") · أعمدة: 2 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `PropertyId uuid NN`; `AmenityId uuid NN`
- **مفاتيح أجنبية صادرة:** AmenityId → Amenities (RESTRICT); PropertyId → Properties (CASCADE)
- **الفهارس:** `IX_PropertyAmenities_AmenityId: USING btree ("AmenityId")`

### PropertyAttributionEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 5 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `UserId uuid`; `EventType varchar(24) NN`; `UtmSource varchar(60)`; `UtmMedium varchar(60)`; `UtmCampaign varchar(60)`; `UtmContent varchar(60)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (RESTRICT)
- **الفهارس:** `IX_PropertyAttributionEvents_CreatedAt: USING btree ("CreatedAt")`; `IX_PropertyAttributionEvents_EventType: USING btree ("EventType")`; `IX_PropertyAttributionEvents_PropertyId_EventType: USING btree ("PropertyId", "EventType")`; `IX_PropertyAttributionEvents_UtmCampaign: USING btree ("UtmCampaign")`; `IX_PropertyAttributionEvents_UtmSource: USING btree ("UtmSource")`

### PropertyImages

- **PK:** PRIMARY KEY ("Id") · أعمدة: 15 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Url varchar(2048) NN`; `PublicId varchar(500) NN`; `AltText varchar(300)`; `IsMain bool NN`; `SortOrder int4 NN`; `PropertyId uuid NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `Caption text`; `ImageType int4 NN`; `ThumbnailUrl text`; `UploadedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE)
- **الفهارس:** `IX_PropertyImages_OneMainPerProperty: USING btree ("PropertyId", "IsMain") WHERE ("IsMain" = true)`; `IX_PropertyImages_PropertyId: USING btree ("PropertyId")`

### PropertyPriceHistories

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `PriceField varchar(30) NN`; `OldValue numeric(18,4)`; `NewValue numeric(18,4)`; `CurrencyCode bpchar(3) NN`; `ChangedByUserId uuid NN`; `ChangedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `FollowersNotifiedAt timestamp`; `OldCurrencyCode bpchar(3)`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE)
- **الفهارس:** `IX_PropertyPriceHistories_FollowersPending: USING btree ("ChangedAt") WHERE ("FollowersNotifiedAt" IS NULL)`; `IX_PropertyPriceHistories_PropertyId_ChangedAt: USING btree ("PropertyId", "ChangedAt")`

### PropertyReviews

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 1 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `ReviewerId uuid NN`; `Rating int4 NN`; `Comment varchar(1000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE); ReviewerId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_PropertyReviews_PropertyId_ReviewerId: USING btree ("PropertyId", "ReviewerId") WHERE (NOT "IsDeleted")`; `IX_PropertyReviews_ReviewerId: USING btree ("ReviewerId")`

### PropertySearchRequests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 26 · CHECK/EXCLUDE: 2 · فهارس غير PK: 5 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `ListingType varchar(20) NN`; `GovernorateId int4 NN`; `DistrictId int4`; `NeighborhoodId int4`; `PropertyTypeId int4`; `MinBudget numeric(18,4)`; `MaxBudget numeric(18,4) NN`; `CurrencyCode bpchar(3) NN`; `MinRooms int4`; `MinArea numeric(10,2)`; `MaxArea numeric(10,2)`; `NeedsBalcony bool NN`; `NeedsElevator bool NN`; `NeedsParking bool NN`; `NeedsFurnished bool NN`; `Details varchar(500)`; `Status varchar(20) NN`; `ExpiresAt timestamp NN`; `ClosedAt timestamp`; `MatchedUpTo timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); PropertyTypeId → PropertyTypes (RESTRICT); UserId → UserAccounts (CASCADE)
- **يُشار إليه من:** SearchRequestMatches
- **الفهارس:** `IX_PropertySearchRequests_Active: USING btree ("GovernorateId", "ListingType", "ExpiresAt") WHERE (("Status")::text = 'Active'::text)`; `IX_PropertySearchRequests_DistrictId: USING btree ("DistrictId")`; `IX_PropertySearchRequests_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_PropertySearchRequests_PropertyTypeId: USING btree ("PropertyTypeId")`; `IX_PropertySearchRequests_UserId_Status: USING btree ("UserId", "Status")`

### PropertyShareEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `UserId uuid`; `Platform varchar(20) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `UtmCampaign varchar(60)`; `UtmContent varchar(60)`; `UtmMedium varchar(60)`; `UtmSource varchar(60)`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (RESTRICT)
- **الفهارس:** `IX_PropertyShareEvents_CreatedAt: USING btree ("CreatedAt")`; `IX_PropertyShareEvents_PropertyId_Platform: USING btree ("PropertyId", "Platform")`; `IX_PropertyShareEvents_UtmCampaign: USING btree ("UtmCampaign")`; `IX_PropertyShareEvents_UtmSource: USING btree ("UtmSource")`

### PropertyTypes

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `Code varchar(80) NN`; `NameAr varchar(100) NN`; `NameEn varchar(100) NN`; `Category varchar(50) NN`; `Icon varchar(100)`; `IsActive bool NN`; `SortOrder int4 NN`
- **يُشار إليه من:** AreaPriceStats, DistributionRules, Properties, PropertySearchRequests, SavedSearches, ValuationInquiries
- **الفهارس:** `IX_PropertyTypes_Category: USING btree ("Category")`; `IX_PropertyTypes_Code: USING btree ("Code")`; `IX_PropertyTypes_IsActive: USING btree ("IsActive")`

### SavedSearches

- **PK:** PRIMARY KEY ("Id") · أعمدة: 32 · CHECK/EXCLUDE: 0 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `Name varchar(150)`; `CountryCode bpchar(2)`; `City varchar(150)`; `Region varchar(150)`; `GovernorateId int4`; `DistrictId int4`; `NeighborhoodId int4`; `PropertyTypeId int4`; `ListingType varchar(20)`; `MinPrice numeric(18,4)`; `MaxPrice numeric(18,4)`; `CurrencyCode bpchar(3)`; `MinRooms int4`; `MaxRooms int4`; `MinArea numeric(10,2)`; `MaxArea numeric(10,2)`; `LastMatchedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `Frequency varchar(10) NN`; `HasBalcony bool`; `HasElevator bool`; `HasParkingSpace bool`; `IsPaused bool NN`; `LastNotifiedAt timestamp`; `NotifiedCount int4 NN`; `FloorFrom int4`; `FloorTo int4`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); PropertyTypeId → PropertyTypes (RESTRICT); UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_SavedSearches_DistrictId: USING btree ("DistrictId")`; `IX_SavedSearches_GovernorateId: USING btree ("GovernorateId")`; `IX_SavedSearches_LastMatchedAt: USING btree ("LastMatchedAt")`; `IX_SavedSearches_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_SavedSearches_PropertyTypeId: USING btree ("PropertyTypeId")`; `IX_SavedSearches_UserId: USING btree ("UserId")`

### SearchRequestMatches

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 1 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `SearchRequestId uuid NN`; `PropertyId uuid NN`; `Score int4 NN`; `Reasons varchar(500) NN`; `Source varchar(20) NN`; `ProposedByUserId uuid`; `ProposedAt timestamp`; `RequesterNotifiedAt timestamp`; `OwnerNotifiedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE); ProposedByUserId → UserAccounts (SET NULL); SearchRequestId → PropertySearchRequests (CASCADE)
- **الفهارس:** `IX_SearchRequestMatches_PropertyId: USING btree ("PropertyId")`; `IX_SearchRequestMatches_ProposedByUserId_ProposedAt: USING btree ("ProposedByUserId", "ProposedAt") WHERE ("ProposedByUserId" IS NOT NULL)`; `IX_SearchRequestMatches_SearchRequestId_PropertyId: USING btree ("SearchRequestId", "PropertyId")`

### TranslationMonthlyUsages

- **PK:** PRIMARY KEY ("Month") · أعمدة: 3 · CHECK/EXCLUDE: 1 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `Month varchar(7) NN`; `Characters int8 NN`; `UpdatedAt timestamp NN`

## المواقع الجغرافية

### Districts

- **PK:** PRIMARY KEY ("Id") · أعمدة: 7 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `GovernorateId int4 NN`; `NameAr varchar(200) NN`; `NameEn varchar(200) NN`; `SortOrder int4 NN`; `IsActive bool NN`; `NameDe varchar(200)`
- **مفاتيح أجنبية صادرة:** GovernorateId → Governorates (RESTRICT)
- **يُشار إليه من:** Agencies, AgencyBranches, AreaPriceStats, Locations, Neighborhoods, Properties, PropertySearchRequests, SavedSearches, ShortStayListings, ValuationInquiries
- **الفهارس:** `IX_Districts_GovernorateId: USING btree ("GovernorateId")`; `IX_Districts_IsActive: USING btree ("IsActive")`

### Governorates

- **PK:** PRIMARY KEY ("Id") · أعمدة: 7 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `NameAr varchar(200) NN`; `NameEn varchar(200) NN`; `CountryCode varchar(5) NN`; `SortOrder int4 NN`; `IsActive bool NN`; `NameDe varchar(200)`
- **يُشار إليه من:** Agencies, AgencyBranches, AreaPriceStats, DistributionRules, Districts, Locations, Properties, PropertySearchRequests, SavedSearches, ShortStayListings, SocialAccounts, UserAccounts, ValuationInquiries
- **الفهارس:** `IX_Governorates_CountryCode: USING btree ("CountryCode")`; `IX_Governorates_IsActive: USING btree ("IsActive")`

### LocationAliases

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `LocationId int4 NN`; `Name varchar(200) NN`; `NormalizedName varchar(250) NN`; `Language varchar(5)`; `Kind varchar(30) NN`; `Source varchar(20) NN`; `CreatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** LocationId → Locations (CASCADE)
- **الفهارس:** `IX_LocationAliases_LocationId_NormalizedName: USING btree ("LocationId", "NormalizedName")`; `IX_LocationAliases_NormalizedName: USING btree ("NormalizedName")`; `IX_LocationAliases_NormalizedName_Trgm: USING gin ("NormalizedName" gin_trgm_ops)`

### LocationChanges

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int8 NN`; `LocationId int4 NN`; `Action varchar(40) NN`; `ActorUserId uuid`; `Reason varchar(500)`; `BeforeJson jsonb`; `AfterJson jsonb`; `At timestamp NN`
- **مفاتيح أجنبية صادرة:** LocationId → Locations (CASCADE)
- **الفهارس:** `IX_LocationChanges_At: USING btree ("At")`; `IX_LocationChanges_LocationId_At: USING btree ("LocationId", "At")`

### LocationImportBatches

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Name varchar(150) NN`; `Source varchar(100) NN`; `License varchar(100)`; `Status varchar(20) NN`; `RowsTotal int4 NN`; `RowsStaged int4 NN`; `RowsSkipped int4 NN`; `ErrorsJson jsonb`; `CreatedBy uuid NN`; `CreatedAt timestamp NN`; `CommittedAt timestamp`
- **يُشار إليه من:** Locations
- **الفهارس:** `IX_LocationImportBatches_CreatedAt: USING btree ("CreatedAt")`

### LocationPolicySettings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 4 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `StreetAutoApprovalEnabled bool NN`; `StreetAutoApprovalMinScore numeric(4,3) NN`; `MaxAutoApprovalsPerUserPerDay int4 NN`; `FuzzyDuplicateThreshold numeric(4,3) NN`; `ExternalLookupEnabled bool NN`; `UpdatedAt timestamp NN`; `UpdatedBy uuid`

### LocationRequests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 27 · CHECK/EXCLUDE: 0 · فهارس غير PK: 6 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Type varchar(20) NN`; `ParentLocationId int4 NN`; `ProposedName varchar(200) NN`; `ProposedNameAr varchar(200)`; `ProposedNameEn varchar(200)`; `ProposedNameDe varchar(200)`; `Latitude numeric(9,6)`; `Longitude numeric(9,6)`; `Source varchar(20) NN`; `ExternalProvider varchar(30)`; `ExternalPlaceId varchar(100)`; `SubmittedByUserId uuid NN`; `PropertyId uuid`; `Status varchar(20) NN`; `ConfidenceScore numeric(4,3)`; `AutoApproved bool NN`; `DecisionCode varchar(40)`; `DecisionReason varchar(500)`; `ValidationJson jsonb`; `DuplicateOfLocationId int4`; `ResultingLocationId int4`; `ReviewedByUserId uuid`; `ReviewedAt timestamp`; `ReviewNotes varchar(500)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** DuplicateOfLocationId → Locations (SET NULL); ParentLocationId → Locations (RESTRICT); PropertyId → Properties (SET NULL); ResultingLocationId → Locations (SET NULL); SubmittedByUserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_LocationRequests_DuplicateOfLocationId: USING btree ("DuplicateOfLocationId")`; `IX_LocationRequests_ParentLocationId_Type_Status: USING btree ("ParentLocationId", "Type", "Status")`; `IX_LocationRequests_PropertyId: USING btree ("PropertyId")`; `IX_LocationRequests_ResultingLocationId: USING btree ("ResultingLocationId")`; `IX_LocationRequests_Status_CreatedAt: USING btree ("Status", "CreatedAt")`; `IX_LocationRequests_SubmittedByUserId_CreatedAt: USING btree ("SubmittedByUserId", "CreatedAt")`

### LocationSuggestions

- **PK:** PRIMARY KEY ("Id") · أعمدة: 15 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Type varchar(20) NN`; `ParentId int4 NN`; `Name varchar(150) NN`; `SubmittedByUserId uuid NN`; `PropertyId uuid`; `Status varchar(20) NN`; `ReviewedByUserId uuid`; `ReviewedAt timestamp`; `ReviewNotes varchar(500)`; `ResultingEntityId int4`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (SET NULL); SubmittedByUserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_LocationSuggestions_PropertyId: USING btree ("PropertyId")`; `IX_LocationSuggestions_Status: USING btree ("Status")`; `IX_LocationSuggestions_SubmittedByUserId: USING btree ("SubmittedByUserId")`; `IX_LocationSuggestions_Type_ParentId_Status: USING btree ("Type", "ParentId", "Status")`

### Locations

- **PK:** PRIMARY KEY ("Id") · أعمدة: 36 · CHECK/EXCLUDE: 5 · فهارس غير PK: 12 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `CountryCode bpchar(2) NN`; `Type varchar(20) NN`; `ParentLocationId int4`; `Path varchar(400) NN`; `Depth int4 NN`; `OfficialName varchar(200) NN`; `NameAr varchar(200) NN`; `NameEn varchar(200) NN`; `NameDe varchar(200)`; `NormalizedKey varchar(250) NN`; `SearchText varchar(1000) NN`; `Latitude numeric(9,6)`; `Longitude numeric(9,6)`; `Source varchar(20) NN`; `ExternalProvider varchar(30)`; `ExternalPlaceId varchar(100)`; `SourceLicense varchar(60)`; `VerificationStatus varchar(20) NN`; `ApprovalStatus varchar(20) NN`; `ConfidenceScore numeric(4,3)`; `AutoApproved bool NN`; `ApprovalReason varchar(500)`; `IsActive bool NN`; `IsArchived bool NN`; `SortOrder int4 NN`; `MergedIntoLocationId int4`; `ImportBatchId uuid`; `LegacyGovernorateId int4`; `LegacyDistrictId int4`; `LegacyNeighborhoodId int4`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `CreatedBy uuid`; `ApprovedBy uuid`; `ApprovedAt timestamp`
- **مفاتيح أجنبية صادرة:** ImportBatchId → LocationImportBatches (RESTRICT); LegacyDistrictId → Districts (RESTRICT); LegacyGovernorateId → Governorates (RESTRICT); LegacyNeighborhoodId → Neighborhoods (RESTRICT); MergedIntoLocationId → Locations (RESTRICT); ParentLocationId → Locations (RESTRICT)
- **يُشار إليه من:** LocationAliases, LocationChanges, LocationRequests, Locations, Properties
- **الفهارس:** `IX_Locations_ApprovalStatus: USING btree ("ApprovalStatus")`; `IX_Locations_CountryCode_Type: USING btree ("CountryCode", "Type")`; `IX_Locations_ImportBatchId: USING btree ("ImportBatchId") WHERE ("ImportBatchId" IS NOT NULL)`; `IX_Locations_LegacyDistrictId: USING btree ("LegacyDistrictId") WHERE ("LegacyDistrictId" IS NOT NULL)`; `IX_Locations_LegacyGovernorateId: USING btree ("LegacyGovernorateId") WHERE ("LegacyGovernorateId" IS NOT NULL)`; `IX_Locations_LegacyNeighborhoodId: USING btree ("LegacyNeighborhoodId") WHERE ("LegacyNeighborhoodId" IS NOT NULL)`; `IX_Locations_MergedIntoLocationId: USING btree ("MergedIntoLocationId") WHERE ("MergedIntoLocationId" IS NOT NULL)`; `IX_Locations_ParentLocationId_Type_SortOrder: USING btree ("ParentLocationId", "Type", "SortOrder")`; `IX_Locations_Path: USING btree ("Path" text_pattern_ops)`; `IX_Locations_SearchText_Trgm: USING gin ("SearchText" gin_trgm_ops)`; `UX_Locations_External: USING btree ("ExternalProvider", "ExternalPlaceId") WHERE (("ExternalPlaceId" IS NOT NULL) AND (NOT "IsArchived"))`; `UX_Locations_Parent_Type_Key: USING btree ("ParentLocationId", "Type", "NormalizedKey") WHERE ((NOT "IsArchived") AND (("ApprovalStatus")::text <> 'Rejected'::text))`

### Neighborhoods

- **PK:** PRIMARY KEY ("Id") · أعمدة: 7 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `DistrictId int4 NN`; `NameAr varchar(200) NN`; `NameEn varchar(200) NN`; `SortOrder int4 NN`; `IsActive bool NN`; `NameDe varchar(200)`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (RESTRICT)
- **يُشار إليه من:** Agencies, AgencyBranches, Locations, Properties, PropertySearchRequests, SavedSearches, ShortStayListings, ValuationInquiries
- **الفهارس:** `IX_Neighborhoods_DistrictId: USING btree ("DistrictId")`; `IX_Neighborhoods_IsActive: USING btree ("IsActive")`

## المكاتب العقارية

### Agencies

- **PK:** PRIMARY KEY ("Id") · أعمدة: 35 · CHECK/EXCLUDE: 0 · فهارس غير PK: 10 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Name varchar(200) NN`; `Slug varchar(120) NN`; `Description varchar(2000)`; `LogoUrl varchar(2048)`; `LogoPublicId varchar(255)`; `ContactEmail varchar(320)`; `ContactPhone varchar(50)`; `City varchar(120)`; `CountryCode bpchar(2) NN`; `LicenseNumber varchar(120)`; `OwnerUserId uuid NN`; `IsActive bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `DistrictId int4`; `GovernorateId int4`; `NeighborhoodId int4`; `ManualReviewFlaggedAt timestamp`; `ManualReviewReason varchar(2000)`; `RequiresManualReview bool NN`; `VerificationStatus varchar(20) NN`; `VerifiedAt timestamp`; `VerifiedByUserId uuid`; `QrCode varchar(12)`; `CoverImagePublicId varchar(255)`; `CoverImageUrl varchar(2048)`; `SocialLinks jsonb`; `Website varchar(300)`; `WorkingHours jsonb`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); OwnerUserId → UserAccounts (RESTRICT); VerifiedByUserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** AgencyBranches, AgencyInvitations, AgencyRatings, AgencyVerificationEvents, Properties, ServiceProviders, ShortStayListings, UserAccounts, ValuationContactConsents, ValuationOfficeInvitations
- **الفهارس:** `IX_Agencies_CountryCode_City: USING btree ("CountryCode", "City")`; `IX_Agencies_DistrictId: USING btree ("DistrictId")`; `IX_Agencies_GovernorateId: USING btree ("GovernorateId")`; `IX_Agencies_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_Agencies_OwnerUserId: USING btree ("OwnerUserId") WHERE ("IsDeleted" = false)`; `IX_Agencies_RequiresManualReview: USING btree ("RequiresManualReview")`; `IX_Agencies_Slug: USING btree ("Slug") WHERE ("IsDeleted" = false)`; `IX_Agencies_VerificationStatus: USING btree ("VerificationStatus")`; `IX_Agencies_VerifiedByUserId: USING btree ("VerifiedByUserId")`; `UX_Agencies_QrCode: USING btree ("QrCode") WHERE ("QrCode" IS NOT NULL)`

### AgencyBranches

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 0 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `Name varchar(100) NN`; `IsMain bool NN`; `GovernorateId int4 NN`; `DistrictId int4`; `NeighborhoodId int4`; `Address varchar(300)`; `ContactPhone varchar(30)`; `Latitude numeric(9,6)`; `Longitude numeric(9,6)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `GeoLocation geography GEN`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (RESTRICT); DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT)
- **يُشار إليه من:** Properties
- **الفهارس:** `IX_AgencyBranches_AgencyId: USING btree ("AgencyId") WHERE (NOT "IsDeleted")`; `IX_AgencyBranches_DistrictId: USING btree ("DistrictId") WHERE (NOT "IsDeleted")`; `IX_AgencyBranches_GeoLocation: USING gist ("GeoLocation") WHERE ((NOT "IsDeleted") AND ("GeoLocation" IS NOT NULL))`; `IX_AgencyBranches_GovernorateId: USING btree ("GovernorateId") WHERE (NOT "IsDeleted")`; `IX_AgencyBranches_NeighborhoodId: USING btree ("NeighborhoodId") WHERE (NOT "IsDeleted")`; `UX_AgencyBranches_AgencyId_Main: USING btree ("AgencyId", "IsMain") WHERE ("IsMain" AND (NOT "IsDeleted"))`

### AgencyInvitations

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `InviterUserId uuid NN`; `TargetUserId uuid NN`; `Status int4 NN`; `ExpiresAt timestamp NN`; `RespondedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (RESTRICT); InviterUserId → UserAccounts (RESTRICT); TargetUserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_AgencyInvitations_AgencyId: USING btree ("AgencyId")`; `IX_AgencyInvitations_AgencyId_TargetUserId_Pending: USING btree ("AgencyId", "TargetUserId") WHERE ("Status" = 0)`; `IX_AgencyInvitations_InviterUserId: USING btree ("InviterUserId")`; `IX_AgencyInvitations_TargetUserId: USING btree ("TargetUserId")`

### AgencyProfileDailyStats

- **PK:** PRIMARY KEY ("AgencyId", "Day", "Type", "Channel", "Source") · أعمدة: 6 · CHECK/EXCLUDE: 0 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `AgencyId uuid NN`; `Day date NN`; `Type varchar(16) NN`; `Channel varchar(16) NN`; `Source varchar(16) NN`; `Count int4 NN`

### AgencyProfileEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `Type varchar(16) NN`; `Channel varchar(16) NN`; `Source varchar(16) NN`; `ViewerKeyHash varchar(64) NN`; `Bucket int8 NN`; `OccurredAt timestamp NN`
- **الفهارس:** `IX_AgencyProfileEvents_Agency_OccurredAt: USING btree ("AgencyId", "OccurredAt")`; `IX_AgencyProfileEvents_OccurredAt: USING btree ("OccurredAt")`; `UX_AgencyProfileEvents_Dedupe: USING btree ("AgencyId", "Type", "Channel", "ViewerKeyHash", "Bucket")`

### AgencyRatings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 4 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `RaterId uuid NN`; `Service int4 NN`; `Professionalism int4 NN`; `Reliability int4 NN`; `OverallExperience int4 NN`; `Comment varchar(1000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (RESTRICT); RaterId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_AgencyRatings_AgencyId_CreatedAt: USING btree ("AgencyId", "CreatedAt")`; `IX_AgencyRatings_AgencyId_RaterId: USING btree ("AgencyId", "RaterId")`; `IX_AgencyRatings_RaterId: USING btree ("RaterId")`

### AgencyVerificationEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `FromStatus varchar(20) NN`; `ToStatus varchar(20) NN`; `ActorUserId uuid NN`; `Reason varchar(1000) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ActorUserId → UserAccounts (RESTRICT); AgencyId → Agencies (RESTRICT)
- **الفهارس:** `IX_AgencyVerificationEvents_ActorUserId: USING btree ("ActorUserId")`; `IX_AgencyVerificationEvents_AgencyId_CreatedAt: USING btree ("AgencyId", "CreatedAt")`

## الإقامة القصيرة

### AccommodationTypes

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `Code varchar(50) NN`; `NameAr varchar(100) NN`; `NameEn varchar(100) NN`; `Category varchar(50) NN`; `Icon varchar(50)`; `IsActive bool NN`; `SortOrder int4 NN`
- **يُشار إليه من:** ShortStayListings
- **الفهارس:** `IX_AccommodationTypes_Code: USING btree ("Code")`; `IX_AccommodationTypes_IsActive: USING btree ("IsActive")`

### AccommodationUnits

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RoomTypeId uuid NN`; `Label varchar(100) NN`; `IsActive bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** RoomTypeId → ShortStayRoomTypes (CASCADE)
- **يُشار إليه من:** ShortStayBookings, UnitBookingRanges
- **الفهارس:** `IX_AccommodationUnits_RoomTypeId: USING btree ("RoomTypeId")`

### HostVerificationRecords

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `Type varchar(30) NN`; `VerifiedAt timestamp NN`; `VerifiedByAdminId uuid NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_HostVerificationRecords_UserId_Type: USING btree ("UserId", "Type")`

### ShortStayBookings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 27 · CHECK/EXCLUDE: 2 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UnitId uuid NN`; `GuestId uuid NN`; `CheckIn date NN`; `CheckOut date NN`; `Adults int4 NN`; `Children int4 NN`; `Infants int4 NN`; `Mode varchar(20) NN`; `PaymentMethod varchar(20) NN`; `TotalAmount numeric(18,4) NN`; `DepositAmount numeric(18,4) NN`; `RemainingAmount numeric(18,4) NN`; `CancellationPolicyFreeCancellationDays int4 NN`; `CancellationPolicyDepositRefundable bool NN`; `CancellationPolicyCustomTermsText varchar(2000)`; `HouseRulesSnapshotText varchar(2000) NN`; `HouseRulesAcceptedAt timestamp NN`; `Status varchar(20) NN`; `HostNote varchar(1000)`; `CancellationReason varchar(1000)`; `RespondedAt timestamp`; `CancelledAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** GuestId → UserAccounts (RESTRICT); UnitId → AccommodationUnits (RESTRICT)
- **يُشار إليه من:** ShortStayReviews, UnitBookingRanges
- **الفهارس:** `IX_ShortStayBookings_GuestId: USING btree ("GuestId")`; `IX_ShortStayBookings_Status: USING btree ("Status")`; `IX_ShortStayBookings_UnitId: USING btree ("UnitId")`

### ShortStayListingAmenities

- **PK:** PRIMARY KEY ("ShortStayListingId", "AmenityId") · أعمدة: 2 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `ShortStayListingId uuid NN`; `AmenityId uuid NN`
- **مفاتيح أجنبية صادرة:** AmenityId → Amenities (RESTRICT); ShortStayListingId → ShortStayListings (CASCADE)
- **الفهارس:** `IX_ShortStayListingAmenities_AmenityId: USING btree ("AmenityId")`

### ShortStayListingPhotos

- **PK:** PRIMARY KEY ("Id") · أعمدة: 13 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Url varchar(1000) NN`; `PublicId varchar(300) NN`; `ThumbnailUrl varchar(1000)`; `AltText varchar(300)`; `IsMain bool NN`; `SortOrder int4 NN`; `UploadedAt timestamp NN`; `ShortStayListingId uuid NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ShortStayListingId → ShortStayListings (CASCADE)
- **الفهارس:** `IX_ShortStayListingPhotos_ShortStayListingId: USING btree ("ShortStayListingId")`

### ShortStayListings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 53 · CHECK/EXCLUDE: 0 · فهارس غير PK: 11 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `OwnerId uuid NN`; `PropertyId uuid`; `AccommodationTypeId int4 NN`; `Title varchar(150) NN`; `Description varchar(4000) NN`; `Capacity int4 NN`; `Bedrooms int4 NN`; `Bathrooms int4 NN`; `CheckInTime time NN`; `CheckOutTime time NN`; `SelfCheckInEnabled bool NN`; `InstantBookingEnabled bool NN`; `RequestBookingEnabled bool NN`; `Latitude numeric(9,6)`; `Longitude numeric(9,6)`; `GovernorateId int4`; `DistrictId int4`; `NeighborhoodId int4`; `City varchar(100)`; `LocationVisibility varchar(20) NN`; `PoolType varchar(20)`; `PoolLocation varchar(20)`; `PoolIsSeasonal bool`; `PoolIsHeated bool`; `CleaningFee numeric(18,4) NN`; `ExtraGuestFee numeric(18,4) NN`; `ExtraBedFee numeric(18,4) NN`; `AllowsSmoking bool NN`; `AllowsParties bool NN`; `AllowsPets bool NN`; `QuietHoursStart time`; `QuietHoursEnd time`; `CustomRulesText varchar(2000)`; `CancellationFreeCancellationDays int4 NN`; `CancellationDepositRefundable bool NN`; `CancellationCustomTermsText varchar(2000)`; `DepositPercentage numeric(5,2)`; `IsPublished bool NN`; `PublishedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `CurrencyCode varchar(3) NN`; `TakenDownAt timestamp`; `TakenDownByUserId uuid`; `TakenDownReason varchar(500)`; `SearchText text NN GEN`; `AgencyId uuid`
- **مفاتيح أجنبية صادرة:** AccommodationTypeId → AccommodationTypes (RESTRICT); AgencyId → Agencies (SET NULL); DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); OwnerId → UserAccounts (RESTRICT); PropertyId → Properties (SET NULL)
- **يُشار إليه من:** ListingTranslations, ShortStayListingAmenities, ShortStayListingPhotos, ShortStayReviews, ShortStayRoomTypes
- **الفهارس:** `IX_ShortStayListings_AccommodationTypeId: USING btree ("AccommodationTypeId")`; `IX_ShortStayListings_AgencyId: USING btree ("AgencyId") WHERE ("AgencyId" IS NOT NULL)`; `IX_ShortStayListings_City: USING btree ("City")`; `IX_ShortStayListings_DistrictId: USING btree ("DistrictId")`; `IX_ShortStayListings_GovernorateId: USING btree ("GovernorateId")`; `IX_ShortStayListings_IsPublished: USING btree ("IsPublished")`; `IX_ShortStayListings_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_ShortStayListings_OwnerId: USING btree ("OwnerId")`; `IX_ShortStayListings_PropertyId: USING btree ("PropertyId")`; `IX_ShortStayListings_SearchText_Trigram: USING gin ("SearchText" gin_trgm_ops)`; `IX_ShortStayListings_TakenDownAt: USING btree ("TakenDownAt") WHERE ("TakenDownAt" IS NOT NULL)`

### ShortStayMinimumStayRules

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RoomTypeId uuid NN`; `MinimumNights int4 NN`; `DateRangeStart date`; `DateRangeEnd date`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** RoomTypeId → ShortStayRoomTypes (CASCADE)
- **الفهارس:** `IX_ShortStayMinimumStayRules_RoomTypeId: USING btree ("RoomTypeId")`

### ShortStayPricingRules

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RoomTypeId uuid NN`; `RuleType varchar(20) NN`; `DayOfWeek int4`; `DateRangeStart date`; `DateRangeEnd date`; `PricePerNight numeric(18,4) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** RoomTypeId → ShortStayRoomTypes (CASCADE)
- **الفهارس:** `IX_ShortStayPricingRules_RoomTypeId: USING btree ("RoomTypeId")`

### ShortStayReviews

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 1 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `BookingId uuid NN`; `ReviewerId uuid NN`; `ShortStayListingId uuid NN`; `Rating int4 NN`; `Comment varchar(2000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** BookingId → ShortStayBookings (RESTRICT); ReviewerId → UserAccounts (RESTRICT); ShortStayListingId → ShortStayListings (RESTRICT)
- **الفهارس:** `IX_ShortStayReviews_BookingId: USING btree ("BookingId")`; `IX_ShortStayReviews_ReviewerId: USING btree ("ReviewerId")`; `IX_ShortStayReviews_ShortStayListingId: USING btree ("ShortStayListingId")`

### ShortStayRoomTypes

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ShortStayListingId uuid NN`; `Name varchar(100) NN`; `BasePricePerNight numeric(18,4) NN`; `Capacity int4`; `IsActive bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ShortStayListingId → ShortStayListings (CASCADE)
- **يُشار إليه من:** AccommodationUnits, ShortStayMinimumStayRules, ShortStayPricingRules
- **الفهارس:** `IX_ShortStayRoomTypes_ShortStayListingId: USING btree ("ShortStayListingId")`

### UnitBookingRanges

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 1 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UnitId uuid NN`; `CheckIn date NN`; `CheckOut date NN`; `Status varchar(20) NN`; `BookingId uuid`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** BookingId → ShortStayBookings (SET NULL); UnitId → AccommodationUnits (CASCADE)
- **الفهارس:** `EX_UnitBookingRanges_NoOverlap: USING gist ("UnitId", daterange("CheckIn", "CheckOut", '[)'::text)) WHERE (("Status")::text = ANY ((ARRAY['Reserved'::character varying, 'CheckedIn'::character varying])::text[]))`; `IX_UnitBookingRanges_BookingId: USING btree ("BookingId")`; `IX_UnitBookingRanges_UnitId_CheckIn_CheckOut: USING btree ("UnitId", "CheckIn", "CheckOut")`

## الخطط والمدفوعات والمعاملات

### Currencies

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id int4 NN`; `Code bpchar(5) NN`; `NameEn varchar(100) NN`; `NameAr varchar(100) NN`; `Symbol varchar(10) NN`; `ExchangeRateToUSD numeric(18,6) NN`; `ExchangeRateUpdatedAt timestamp NN`; `IsBaseCurrency bool NN`; `IsActive bool NN`; `DecimalPlaces int4 NN`
- **يُشار إليه من:** ServiceOfferings, ServiceRequests, Transactions
- **الفهارس:** `IX_Currencies_Code: USING btree ("Code")`; `IX_Currencies_IsActive: USING btree ("IsActive")`

### Offers

- **PK:** PRIMARY KEY ("Id") · أعمدة: 16 · CHECK/EXCLUDE: 2 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Name varchar(150) NN`; `Description varchar(1000)`; `DiscountType varchar(20) NN`; `DiscountValue numeric(10,2) NN`; `TargetPlanTier varchar(30)`; `StartsAtUtc timestamp NN`; `EndsAtUtc timestamp`; `MaxRedemptions int4`; `RedeemedCount int4 NN`; `Status varchar(20) NN`; `Terms varchar(2000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **يُشار إليه من:** Leads, MarketingEvents
- **الفهارس:** `IX_Offers_Status_StartsAtUtc_EndsAtUtc: USING btree ("Status", "StartsAtUtc", "EndsAtUtc")`

### PaymentAuditLogs

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `OccurredAt timestamp NN`; `ActorType varchar(20) NN`; `ActorUserId uuid`; `Action varchar(80) NN`; `OrderId uuid`; `RefundId uuid`; `SubscriptionId uuid`; `Details varchar(4000)`; `CorrelationId varchar(64)`
- **الفهارس:** `IX_PaymentAuditLogs_Action: USING btree ("Action")`; `IX_PaymentAuditLogs_OccurredAt: USING btree ("OccurredAt")`; `IX_PaymentAuditLogs_OrderId_OccurredAt: USING btree ("OrderId", "OccurredAt") WHERE ("OrderId" IS NOT NULL)`; `IX_PaymentAuditLogs_RefundId: USING btree ("RefundId") WHERE ("RefundId" IS NOT NULL)`

### PaymentEntitlements

- **PK:** PRIMARY KEY ("Id") · أعمدة: 16 · CHECK/EXCLUDE: 0 · فهارس غير PK: 5 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `OrderId uuid NN`; `UserId uuid NN`; `ProductType varchar(30) NN`; `PlanId uuid`; `PropertyId uuid`; `Status varchar(20) NN`; `StartsAt timestamp`; `EndsAt timestamp`; `GrantedAt timestamp`; `FailureReason varchar(500)`; `RevokedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OrderId → PaymentOrders (RESTRICT); PlanId → Plans (RESTRICT); PropertyId → Properties (RESTRICT); UserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_PaymentEntitlements_OrderId: USING btree ("OrderId")`; `IX_PaymentEntitlements_PlanId: USING btree ("PlanId")`; `IX_PaymentEntitlements_PropertyId: USING btree ("PropertyId")`; `IX_PaymentEntitlements_Status: USING btree ("Status") WHERE (("Status")::text = 'Failed'::text)`; `IX_PaymentEntitlements_UserId_Status: USING btree ("UserId", "Status")`

### PaymentInvoices

- **PK:** PRIMARY KEY ("Id") · أعمدة: 30 · CHECK/EXCLUDE: 1 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Number varchar(30) NN`; `Kind varchar(20) NN`; `OrderId uuid NN`; `RelatedInvoiceId uuid`; `RefundId uuid`; `UserId uuid NN`; `SubscriptionId uuid`; `SellerName varchar(200) NN`; `SellerAddress varchar(500) NN`; `SellerTaxId varchar(60)`; `SellerCountry varchar(2) NN`; `CustomerName varchar(200) NN`; `CustomerEmail varchar(256)`; `CustomerCountry varchar(2)`; `Description varchar(300) NN`; `CurrencyCode varchar(3) NN`; `NetAmount numeric(18,4) NN`; `TaxRatePercent numeric(7,4) NN`; `TaxAmount numeric(18,4) NN`; `GrossAmount numeric(18,4) NN`; `IssuedAt timestamp NN`; `PaymentDate timestamp`; `PaymentReference varchar(200)`; `PeriodStart timestamp`; `PeriodEnd timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OrderId → PaymentOrders (RESTRICT); RefundId → PaymentRefunds (RESTRICT); RelatedInvoiceId → PaymentInvoices (RESTRICT); SubscriptionId → PaymentSubscriptions (RESTRICT); UserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** PaymentInvoices
- **الفهارس:** `IX_PaymentInvoices_Number: USING btree ("Number")`; `IX_PaymentInvoices_OneCreditNotePerRefund: USING btree ("RefundId") WHERE ("RefundId" IS NOT NULL)`; `IX_PaymentInvoices_OneInvoicePerOrder: USING btree ("OrderId") WHERE (("Kind")::text = 'Invoice'::text)`; `IX_PaymentInvoices_RelatedInvoiceId: USING btree ("RelatedInvoiceId")`; `IX_PaymentInvoices_SubscriptionId: USING btree ("SubscriptionId")`; `IX_PaymentInvoices_UserId_IssuedAt: USING btree ("UserId", "IssuedAt")`

### PaymentNumberCounters

- **PK:** PRIMARY KEY ("Key") · أعمدة: 2 · CHECK/EXCLUDE: 1 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `Key varchar(40) NN`; `LastValue int8 NN`

### PaymentOrders

- **PK:** PRIMARY KEY ("Id") · أعمدة: 38 · CHECK/EXCLUDE: 4 · فهارس غير PK: 10 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `OrderNumber varchar(32) NN`; `UserId uuid NN`; `ProductType varchar(30) NN`; `ProductCode varchar(60)`; `PlanId uuid`; `PropertyId uuid`; `Description varchar(300) NN`; `BillingInterval varchar(20) NN`; `PeriodDays int4 NN`; `CurrencyCode varchar(3) NN`; `UnitAmount numeric(18,4) NN`; `DiscountAmount numeric(18,4) NN`; `TaxRatePercent numeric(7,4) NN`; `TaxAmount numeric(18,4) NN`; `TotalAmount numeric(18,4) NN`; `TotalAmountUsd numeric(18,4) NN`; `ExchangeRateToUsd numeric(28,12) NN`; `PriceSource varchar(120) NN`; `Status varchar(30) NN`; `Channel varchar(30) NN`; `ProviderCode varchar(40)`; `IdempotencyKey varchar(100) NN`; `CorrelationId varchar(64) NN`; `ExpiresAt timestamp NN`; `PaidAt timestamp`; `FailureCode varchar(100)`; `RefundedAmount numeric(18,4) NN`; `FeeTransactionId uuid`; `IsRenewal bool NN`; `SubscriptionId uuid`; `AutoRenewRequested bool NN`; `ConsentAcceptedAt timestamp`; `ConsentTermsVersion varchar(40)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** FeeTransactionId → Transactions (RESTRICT); PlanId → Plans (RESTRICT); PropertyId → Properties (RESTRICT); UserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** PaymentEntitlements, PaymentInvoices, PaymentOutbox, PaymentRefunds, PaymentSubscriptions, PaymentTransactions, PaymentWebhookEvents
- **الفهارس:** `IX_PaymentOrders_FeeTransactionId: USING btree ("FeeTransactionId")`; `IX_PaymentOrders_OrderNumber: USING btree ("OrderNumber")`; `IX_PaymentOrders_PaidAt: USING btree ("PaidAt") WHERE ("PaidAt" IS NOT NULL)`; `IX_PaymentOrders_PlanId: USING btree ("PlanId")`; `IX_PaymentOrders_PropertyId: USING btree ("PropertyId") WHERE ("PropertyId" IS NOT NULL)`; `IX_PaymentOrders_ProviderCode_Status: USING btree ("ProviderCode", "Status")`; `IX_PaymentOrders_Status_CreatedAt: USING btree ("Status", "CreatedAt")`; `IX_PaymentOrders_SubscriptionId: USING btree ("SubscriptionId") WHERE ("SubscriptionId" IS NOT NULL)`; `IX_PaymentOrders_UserId_CreatedAt: USING btree ("UserId", "CreatedAt")`; `IX_PaymentOrders_UserId_IdempotencyKey: USING btree ("UserId", "IdempotencyKey")`

### PaymentOutbox

- **PK:** PRIMARY KEY ("Id") · أعمدة: 13 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Type varchar(30) NN`; `OrderId uuid NN`; `DedupeKey varchar(100) NN`; `Status varchar(20) NN`; `Attempts int4 NN`; `NextAttemptAt timestamp NN`; `LastError varchar(1000)`; `ProcessedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OrderId → PaymentOrders (RESTRICT)
- **الفهارس:** `IX_PaymentOutbox_DedupeKey: USING btree ("DedupeKey")`; `IX_PaymentOutbox_OrderId: USING btree ("OrderId")`; `IX_PaymentOutbox_Status_NextAttemptAt: USING btree ("Status", "NextAttemptAt")`

### PaymentProviderSettings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Code varchar(40) NN`; `DisplayName varchar(100) NN`; `Environment varchar(20) NN`; `IsEnabled bool NN`; `Currencies text[] NN`; `Countries text[] NN`; `BusinessApprovalNote varchar(500)`; `BusinessApprovedAt timestamp`; `UpdatedByUserId uuid`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **الفهارس:** `IX_PaymentProviderSettings_Code: USING btree ("Code")`

### PaymentRefunds

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 2 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `OrderId uuid NN`; `Amount numeric(18,4) NN`; `CurrencyCode varchar(3) NN`; `Reason varchar(500) NN`; `Source varchar(20) NN`; `Status varchar(20) NN`; `RequestedByUserId uuid`; `DecidedByUserId uuid`; `DecidedAt timestamp`; `DecisionNote varchar(1000)`; `ProviderRefundReference varchar(200)`; `FailureReason varchar(500)`; `ProcessedAt timestamp`; `IdempotencyKey varchar(120) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** DecidedByUserId → UserAccounts (RESTRICT); OrderId → PaymentOrders (RESTRICT); RequestedByUserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** PaymentInvoices
- **الفهارس:** `IX_PaymentRefunds_DecidedByUserId: USING btree ("DecidedByUserId")`; `IX_PaymentRefunds_IdempotencyKey: USING btree ("IdempotencyKey")`; `IX_PaymentRefunds_OrderId_Status: USING btree ("OrderId", "Status")`; `IX_PaymentRefunds_ProviderRefundReference: USING btree ("ProviderRefundReference") WHERE ("ProviderRefundReference" IS NOT NULL)`; `IX_PaymentRefunds_RequestedByUserId: USING btree ("RequestedByUserId")`; `IX_PaymentRefunds_Status_CreatedAt: USING btree ("Status", "CreatedAt")`

### PaymentSubscriptions

- **PK:** PRIMARY KEY ("Id") · أعمدة: 28 · CHECK/EXCLUDE: 3 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `PlanId uuid NN`; `PlanTier varchar(30) NN`; `Interval varchar(20) NN`; `Status varchar(20) NN`; `CurrentPeriodStart timestamp NN`; `CurrentPeriodEnd timestamp NN`; `CancelAtPeriodEnd bool NN`; `CancelledAt timestamp`; `PendingPlanId uuid`; `PendingPlanTier varchar(30)`; `AutoRenew bool NN`; `RenewalAuthorization varchar(20) NN`; `ConsentAcceptedAt timestamp`; `ConsentTermsVersion varchar(40)`; `ConsentAmount numeric(18,4)`; `ConsentCurrencyCode varchar(3)`; `ConsentProviderCode varchar(40)`; `ConsentPaymentMethodRef varchar(200)`; `RenewalAttempts int4 NN`; `NextRenewalAttemptAt timestamp`; `GraceEndsAt timestamp`; `LatestOrderId uuid`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** LatestOrderId → PaymentOrders (RESTRICT); PendingPlanId → Plans (RESTRICT); PlanId → Plans (RESTRICT); UserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** PaymentInvoices
- **الفهارس:** `IX_PaymentSubscriptions_LatestOrderId: USING btree ("LatestOrderId")`; `IX_PaymentSubscriptions_OneLivePerUser: USING btree ("UserId") WHERE (("Status")::text = ANY ((ARRAY['Active'::character varying, 'PastDue'::character varying])::text[]))`; `IX_PaymentSubscriptions_PendingPlanId: USING btree ("PendingPlanId")`; `IX_PaymentSubscriptions_PlanId: USING btree ("PlanId")`; `IX_PaymentSubscriptions_Status_CurrentPeriodEnd: USING btree ("Status", "CurrentPeriodEnd")`; `IX_PaymentSubscriptions_Status_NextRenewalAttemptAt: USING btree ("Status", "NextRenewalAttemptAt")`

### PaymentTransactions

- **PK:** PRIMARY KEY ("Id") · أعمدة: 18 · CHECK/EXCLUDE: 2 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `OrderId uuid NN`; `Kind varchar(20) NN`; `ProviderCode varchar(40) NN`; `ProviderReference varchar(200) NN`; `ProviderPaymentId varchar(200)`; `Amount numeric(18,4) NN`; `CurrencyCode varchar(3) NN`; `Status varchar(20) NN`; `RawStatus varchar(100)`; `FailureCode varchar(100)`; `CheckoutUrl varchar(2000)`; `PaymentMethodRef varchar(200)`; `SettledAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OrderId → PaymentOrders (RESTRICT)
- **الفهارس:** `IX_PaymentTransactions_OrderId_Kind: USING btree ("OrderId", "Kind")`; `IX_PaymentTransactions_ProviderCode_ProviderPaymentId: USING btree ("ProviderCode", "ProviderPaymentId") WHERE ("ProviderPaymentId" IS NOT NULL)`; `IX_PaymentTransactions_ProviderCode_ProviderReference: USING btree ("ProviderCode", "ProviderReference")`

### PaymentWebhookEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 1 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ProviderCode varchar(40) NN`; `ProviderEventId varchar(200) NN`; `EventType varchar(100) NN`; `PayloadHash varchar(64) NN`; `Payload varchar(32000) NN`; `NormalizedEvent varchar(8000) NN`; `Status varchar(20) NN`; `Attempts int4 NN`; `NextAttemptAt timestamp NN`; `LastError varchar(1000)`; `ReceivedAt timestamp NN`; `ProcessedAt timestamp`; `OrderId uuid`; `CorrelationId varchar(64)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OrderId → PaymentOrders (RESTRICT)
- **الفهارس:** `IX_PaymentWebhookEvents_OrderId: USING btree ("OrderId") WHERE ("OrderId" IS NOT NULL)`; `IX_PaymentWebhookEvents_ProviderCode_ProviderEventId: USING btree ("ProviderCode", "ProviderEventId")`; `IX_PaymentWebhookEvents_ReceivedAt: USING btree ("ReceivedAt")`; `IX_PaymentWebhookEvents_Status_NextAttemptAt: USING btree ("Status", "NextAttemptAt")`

### PlanRequests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `PlanId uuid NN`; `Status int4 NN`; `ResolvedByUserId uuid`; `ResolvedAt timestamp`; `ResolutionNote varchar(1000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PlanId → Plans (RESTRICT); UserId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_PlanRequests_PlanId: USING btree ("PlanId")`; `IX_PlanRequests_Status_CreatedAt: USING btree ("Status", "CreatedAt")`; `IX_PlanRequests_UserId_Pending: USING btree ("UserId") WHERE ("Status" = 0)`

### Plans

- **PK:** PRIMARY KEY ("Id") · أعمدة: 13 · CHECK/EXCLUDE: 1 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Tier varchar(30) NN`; `NameKey varchar(100) NN`; `TaglineKey varchar(100) NN`; `PriceKind varchar(20) NN`; `PriceUsd numeric(10,2)`; `FeatureKeys text[] NN`; `NoteKey varchar(100)`; `CtaKey varchar(100) NN`; `IsRecommended bool NN`; `IsActive bool NN`; `DisplayOrder int4 NN`; `ListingLimit int4`
- **يُشار إليه من:** PaymentEntitlements, PaymentOrders, PaymentSubscriptions, PlanRequests, UserAccounts
- **الفهارس:** `IX_Plans_IsActive: USING btree ("IsActive")`; `IX_Plans_Tier: USING btree ("Tier")`

### Transactions

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 0 · فهارس غير PK: 8 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `BookingId uuid`; `PropertyId uuid NN`; `PayerId uuid NN`; `ReceiverId uuid`; `TransactionType varchar(30) NN`; `Amount numeric(18,2) NN`; `CurrencyId int4 NN`; `AmountInUSD numeric(18,2) NN`; `ExchangeRateUsed numeric(18,6) NN`; `PaymentMethod varchar(30) NN`; `Status varchar(30) NN`; `ReferenceNumber varchar(100)`; `Notes varchar(1000)`; `TransactedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** BookingId → VisitRequests (SET NULL); CurrencyId → Currencies (RESTRICT); PayerId → UserAccounts (RESTRICT); PropertyId → Properties (RESTRICT); ReceiverId → UserAccounts (RESTRICT)
- **يُشار إليه من:** PaymentOrders
- **الفهارس:** `IX_Transactions_BookingId: USING btree ("BookingId")`; `IX_Transactions_CurrencyId: USING btree ("CurrencyId")`; `IX_Transactions_PayerId: USING btree ("PayerId")`; `IX_Transactions_PropertyId: USING btree ("PropertyId")`; `IX_Transactions_ReceiverId: USING btree ("ReceiverId")`; `IX_Transactions_ReferenceNumber: USING btree ("ReferenceNumber") WHERE ("ReferenceNumber" IS NOT NULL)`; `IX_Transactions_Status: USING btree ("Status")`; `IX_Transactions_TransactedAt: USING btree ("TransactedAt")`

## الخدمات والتقييم العقاري

### ServiceOfferings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 16 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ServiceProviderId uuid NN`; `Category varchar(30) NN`; `Title varchar(200) NN`; `Description varchar(3000)`; `BasePrice numeric(18,2)`; `CurrencyId int4`; `EstimatedDurationDays int4`; `IsActive bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** CurrencyId → Currencies (RESTRICT); ServiceProviderId → ServiceProviders (RESTRICT)
- **يُشار إليه من:** ServiceRequests
- **الفهارس:** `IX_ServiceOfferings_Category_IsActive: USING btree ("Category", "IsActive")`; `IX_ServiceOfferings_CurrencyId: USING btree ("CurrencyId")`; `IX_ServiceOfferings_ServiceProviderId: USING btree ("ServiceProviderId")`

### ServiceProviderApplications

- **PK:** PRIMARY KEY ("Id") · أعمدة: 27 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Number int8 NN`; `ApplicantUserId uuid NN`; `ApplicantType varchar(20) NN`; `DisplayName varchar(150) NN`; `ContactName varchar(150) NN`; `ContactEmail varchar(320)`; `ContactPhone varchar(50)`; `RequestedCategories text[] NN`; `RequestedGovernorateIds int4[] NN`; `Experience varchar(3000) NN`; `CompanyName varchar(200)`; `LicenseNumber varchar(100)`; `Status varchar(20) NN`; `InfoRequest varchar(2000)`; `DecisionReason varchar(2000)`; `ReviewedByUserId uuid`; `ReviewedAt timestamp`; `ServiceProviderId uuid`; `TermsAcceptedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** ApplicantUserId → UserAccounts (RESTRICT); ServiceProviderId → ServiceProviders (RESTRICT)
- **يُشار إليه من:** ServiceProviderEvents
- **الفهارس:** `IX_ServiceProviderApplications_Number: USING btree ("Number")`; `IX_ServiceProviderApplications_OpenPerApplicant: USING btree ("ApplicantUserId") WHERE (("IsDeleted" = false) AND (("Status")::text = ANY ((ARRAY['Pending'::character varying, 'NeedsInfo'::character varying])::text[])))`; `IX_ServiceProviderApplications_ServiceProviderId: USING btree ("ServiceProviderId")`; `IX_ServiceProviderApplications_Status_CreatedAt: USING btree ("Status", "CreatedAt")`

### ServiceProviderEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ApplicationId uuid`; `ServiceProviderId uuid`; `ActorUserId uuid`; `Type varchar(40) NN`; `Note varchar(2000)`; `IsInternal bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ApplicationId → ServiceProviderApplications (RESTRICT); ServiceProviderId → ServiceProviders (RESTRICT)
- **الفهارس:** `IX_ServiceProviderEvents_ApplicationId_CreatedAt: USING btree ("ApplicationId", "CreatedAt")`; `IX_ServiceProviderEvents_ServiceProviderId_CreatedAt: USING btree ("ServiceProviderId", "CreatedAt")`

### ServiceProviders

- **PK:** PRIMARY KEY ("Id") · أعمدة: 22 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `AgencyId uuid`; `DisplayName varchar(150) NN`; `Bio varchar(2000)`; `LogoUrl varchar(2048)`; `LogoPublicId varchar(255)`; `ContactEmail varchar(320)`; `ContactPhone varchar(50)`; `VerificationLevel varchar(30) NN`; `IsActive bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `ApprovedCategories text[] NN`; `CoverageGovernorateIds int4[] NN`; `Status varchar(20) NN`; `StatusReason varchar(2000)`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (SET NULL); UserId → UserAccounts (RESTRICT)
- **يُشار إليه من:** ServiceOfferings, ServiceProviderApplications, ServiceProviderEvents, ServiceRequests, ServiceReviews
- **الفهارس:** `IX_ServiceProviders_AgencyId: USING btree ("AgencyId")`; `IX_ServiceProviders_UserId: USING btree ("UserId") WHERE ("IsDeleted" = false)`

### ServiceRequestDocuments

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ServiceRequestId uuid NN`; `FileUrl varchar(2048) NN`; `FilePublicId varchar(255)`; `FileType varchar(100) NN`; `FileName varchar(255) NN`; `UploadedByUserId uuid NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ServiceRequestId → ServiceRequests (CASCADE)
- **الفهارس:** `IX_ServiceRequestDocuments_ServiceRequestId: USING btree ("ServiceRequestId")`

### ServiceRequestMessages

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ServiceRequestId uuid NN`; `SenderUserId uuid NN`; `SenderParty varchar(20) NN`; `Body varchar(1000) NN`; `ReadAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** SenderUserId → UserAccounts (RESTRICT); ServiceRequestId → ServiceRequests (CASCADE)
- **الفهارس:** `IX_ServiceRequestMessages_SenderUserId: USING btree ("SenderUserId")`; `IX_ServiceRequestMessages_ServiceRequestId_CreatedAt: USING btree ("ServiceRequestId", "CreatedAt")`

### ServiceRequestStatusHistories

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ServiceRequestId uuid NN`; `FromStatus varchar(20)`; `ToStatus varchar(20) NN`; `ChangedByUserId uuid`; `Note varchar(1000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** ServiceRequestId → ServiceRequests (CASCADE)
- **الفهارس:** `IX_ServiceRequestStatusHistories_ServiceRequestId: USING btree ("ServiceRequestId")`

### ServiceRequests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 38 · CHECK/EXCLUDE: 0 · فهارس غير PK: 9 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RequestNumber varchar(20) NN`; `PropertyId uuid NN`; `RequesterId uuid NN`; `ServiceProviderId uuid NN`; `ServiceOfferingId uuid NN`; `Category varchar(30) NN`; `Status varchar(20) NN`; `RequesterNote varchar(1000)`; `ProviderNote varchar(1000)`; `ScheduledAt timestamp`; `QuotedPrice numeric(18,2)`; `QuotedPriceCurrencyId int4`; `FinalPrice numeric(18,2)`; `FinalPriceCurrencyId int4`; `RejectionReason varchar(500)`; `CancellationReason varchar(500)`; `CompletedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `NotCompletedAt timestamp`; `OutcomeNote varchar(500)`; `OutcomeReason varchar(30)`; `RequesterAnswer varchar(20)`; `RequesterFeedbackAt timestamp`; `RequesterFeedbackNote varchar(500)`; `RequesterReason varchar(30)`; `ConfirmedAt timestamp`; `ExpiredAt timestamp`; `ExpiredWaitingOn varchar(20)`; `Intent varchar(20)`; `LastActivityAt timestamp NN`; `ReminderSentAt timestamp`
- **مفاتيح أجنبية صادرة:** FinalPriceCurrencyId → Currencies (RESTRICT); PropertyId → Properties (RESTRICT); QuotedPriceCurrencyId → Currencies (RESTRICT); RequesterId → UserAccounts (RESTRICT); ServiceOfferingId → ServiceOfferings (RESTRICT); ServiceProviderId → ServiceProviders (RESTRICT)
- **يُشار إليه من:** ServiceRequestDocuments, ServiceRequestMessages, ServiceRequestStatusHistories, ServiceReviews
- **الفهارس:** `IX_ServiceRequests_CreatedAt: USING btree ("CreatedAt")`; `IX_ServiceRequests_FinalPriceCurrencyId: USING btree ("FinalPriceCurrencyId")`; `IX_ServiceRequests_PropertyId_RequesterId_ServiceOfferingId_St~: USING btree ("PropertyId", "RequesterId", "ServiceOfferingId", "Status")`; `IX_ServiceRequests_QuotedPriceCurrencyId: USING btree ("QuotedPriceCurrencyId")`; `IX_ServiceRequests_RequestNumber: USING btree ("RequestNumber") WHERE ("IsDeleted" = false)`; `IX_ServiceRequests_RequesterId: USING btree ("RequesterId")`; `IX_ServiceRequests_ServiceOfferingId: USING btree ("ServiceOfferingId")`; `IX_ServiceRequests_ServiceProviderId: USING btree ("ServiceProviderId")`; `IX_ServiceRequests_Status_LastActivityAt: USING btree ("Status", "LastActivityAt")`

### ServiceReviews

- **PK:** PRIMARY KEY ("Id") · أعمدة: 13 · CHECK/EXCLUDE: 1 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `ServiceRequestId uuid NN`; `ServiceProviderId uuid NN`; `ReviewerId uuid NN`; `Rating int4 NN`; `Comment varchar(2000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `HiddenAt timestamp`; `HiddenReason varchar(300)`; `IsHidden bool NN`
- **مفاتيح أجنبية صادرة:** ReviewerId → UserAccounts (RESTRICT); ServiceProviderId → ServiceProviders (RESTRICT); ServiceRequestId → ServiceRequests (RESTRICT)
- **الفهارس:** `IX_ServiceReviews_ReviewerId: USING btree ("ReviewerId")`; `IX_ServiceReviews_ServiceProviderId: USING btree ("ServiceProviderId")`; `IX_ServiceReviews_ServiceRequestId: USING btree ("ServiceRequestId") WHERE ("IsDeleted" = false)`

### ValuationContactConsents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InquiryId uuid NN`; `InvitationId uuid NN`; `AgencyId uuid NN`; `ContactPhone varchar(50)`; `ContactEmail varchar(320)`; `ConsentedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (RESTRICT); InquiryId → ValuationInquiries (RESTRICT); InvitationId → ValuationOfficeInvitations (RESTRICT)
- **الفهارس:** `IX_ValuationContactConsents_AgencyId: USING btree ("AgencyId")`; `IX_ValuationContactConsents_InquiryId: USING btree ("InquiryId")`; `IX_ValuationContactConsents_InvitationId: USING btree ("InvitationId")`

### ValuationInquiries

- **PK:** PRIMARY KEY ("Id") · أعمدة: 18 · CHECK/EXCLUDE: 0 · فهارس غير PK: 7 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RequesterId uuid`; `PropertyTypeId int4`; `Area numeric`; `Rooms int4`; `GovernorateId int4 NN`; `DistrictId int4`; `NeighborhoodId int4`; `RequestType int4 NN`; `Status int4 NN`; `ExpiresAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `ExpiryNotifiedAt timestamp`; `ReminderSentAt timestamp`; `ResultReadyNotifiedAt timestamp`
- **مفاتيح أجنبية صادرة:** DistrictId → Districts (RESTRICT); GovernorateId → Governorates (RESTRICT); NeighborhoodId → Neighborhoods (RESTRICT); PropertyTypeId → PropertyTypes (RESTRICT); RequesterId → UserAccounts (RESTRICT)
- **يُشار إليه من:** ValuationContactConsents, ValuationOfficeInvitations
- **الفهارس:** `IX_ValuationInquiries_DistrictId: USING btree ("DistrictId")`; `IX_ValuationInquiries_GovernorateId: USING btree ("GovernorateId")`; `IX_ValuationInquiries_NeighborhoodId: USING btree ("NeighborhoodId")`; `IX_ValuationInquiries_PropertyTypeId: USING btree ("PropertyTypeId")`; `IX_ValuationInquiries_RequesterId: USING btree ("RequesterId")`; `IX_ValuationInquiries_Status_CreatedAt: USING btree ("Status", "CreatedAt")`; `IX_ValuationInquiries_Status_ExpiresAt: USING btree ("Status", "ExpiresAt")`

### ValuationOfficeInvitations

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `AgencyId uuid NN`; `InquiryId uuid NN`; `Status int4 NN`; `MatchLevel int4 NN`; `SentAt timestamp NN`; `RespondedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `ExpiryNotifiedAt timestamp`
- **مفاتيح أجنبية صادرة:** AgencyId → Agencies (RESTRICT); InquiryId → ValuationInquiries (RESTRICT)
- **يُشار إليه من:** ValuationContactConsents, ValuationOfficeResponses
- **الفهارس:** `IX_ValuationOfficeInvitations_AgencyId_InquiryId: USING btree ("AgencyId", "InquiryId")`; `IX_ValuationOfficeInvitations_InquiryId: USING btree ("InquiryId")`; `IX_ValuationOfficeInvitations_Status: USING btree ("Status")`

### ValuationOfficeResponses

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InvitationId uuid NN`; `EstimatedPrice numeric(18,4) NN`; `Notes varchar(2000)`; `SubmittedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CurrencyCode varchar(3)`
- **مفاتيح أجنبية صادرة:** InvitationId → ValuationOfficeInvitations (RESTRICT)
- **الفهارس:** `IX_ValuationOfficeResponses_InvitationId: USING btree ("InvitationId")`

## التفاعل والرسائل والإشعارات

### ContactMessages

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Name varchar(150) NN`; `Email varchar(320) NN`; `Subject varchar(300)`; `Body varchar(5000) NN`; `IsRead bool NN`; `ReadAt timestamp`; `IpAddress varchar(512)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **الفهارس:** `IX_ContactMessages_CreatedAt: USING btree ("CreatedAt")`; `IX_ContactMessages_IsRead: USING btree ("IsRead")`

### Messages

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Content varchar(3000) NN`; `SenderId uuid NN`; `ReceiverId uuid NN`; `PropertyId uuid NN`; `IsRead bool NN`; `ReadAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (CASCADE); ReceiverId → UserAccounts (RESTRICT); SenderId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_Messages_IsRead: USING btree ("IsRead")`; `IX_Messages_PropertyId: USING btree ("PropertyId")`; `IX_Messages_ReceiverId: USING btree ("ReceiverId")`; `IX_Messages_SenderId_ReceiverId_PropertyId: USING btree ("SenderId", "ReceiverId", "PropertyId")`

### Notifications

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RecipientId uuid NN`; `Type int4 NN`; `Message varchar(500) NN`; `PropertyId uuid`; `RelatedEntityId uuid`; `IsRead bool NN`; `ReadAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `DedupeKey varchar(160)`; `Priority int4 NN`
- **مفاتيح أجنبية صادرة:** RecipientId → UserAccounts (CASCADE)
- **الفهارس:** `IX_Notifications_PropertyId: USING btree ("PropertyId")`; `IX_Notifications_Recipient_Read_CreatedAt: USING btree ("RecipientId", "IsRead", "CreatedAt")`; `UX_Notifications_Recipient_DedupeKey: USING btree ("RecipientId", "DedupeKey") WHERE ("DedupeKey" IS NOT NULL)`

### UserRatings

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 6 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `RatedUserId uuid NN`; `RaterId uuid NN`; `Credibility int4 NN`; `Safety int4 NN`; `ResponseSpeed int4 NN`; `Transparency int4 NN`; `Comment varchar(1000)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `Conduct int4`; `InformationAccuracy int4`
- **مفاتيح أجنبية صادرة:** RatedUserId → UserAccounts (RESTRICT); RaterId → UserAccounts (RESTRICT)
- **الفهارس:** `IX_UserRatings_RatedUserId_RaterId: USING btree ("RatedUserId", "RaterId")`; `IX_UserRatings_RaterId: USING btree ("RaterId")`

### VisitRequests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `RequesterId uuid NN`; `VisitorName varchar(150) NN`; `VisitorPhone varchar(30) NN`; `VisitorNote varchar(500)`; `ProposedAt timestamp NN`; `OwnerNote varchar(500)`; `RespondedAt timestamp`; `Status int4 NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (RESTRICT); RequesterId → UserAccounts (RESTRICT)
- **يُشار إليه من:** Transactions
- **الفهارس:** `IX_VisitRequests_PropertyId_RequesterId_Open: USING btree ("PropertyId", "RequesterId") WHERE (("Status" = ANY (ARRAY[0, 5])) AND (NOT "IsDeleted"))`; `IX_VisitRequests_PropertyId_RequesterId_Status: USING btree ("PropertyId", "RequesterId", "Status")`; `IX_VisitRequests_RequesterId: USING btree ("RequesterId")`

## الاستثمار

### InvestmentDocuments

- **PK:** PRIMARY KEY ("Id") · أعمدة: 18 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InvestmentProjectId uuid NN`; `DocumentType varchar(30) NN`; `FileName varchar(300) NN`; `StorageProvider varchar(50) NN`; `StorageKey varchar(500) NN`; `Url varchar(2000) NN`; `Version int4 NN`; `DocumentHash varchar(128)`; `IsPublic bool NN`; `PublishedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE)
- **الفهارس:** `IX_InvestmentDocuments_InvestmentProjectId_IsPublic: USING btree ("InvestmentProjectId", "IsPublic")`

### InvestmentInterests

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `InvestmentProjectId uuid NN`; `Status varchar(20) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE); UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_InvestmentInterests_InvestmentProjectId: USING btree ("InvestmentProjectId")`; `IX_InvestmentInterests_UserId_InvestmentProjectId: USING btree ("UserId", "InvestmentProjectId")`

### InvestmentProjectFinancials

- **PK:** PRIMARY KEY ("Id") · أعمدة: 18 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InvestmentProjectId uuid NN`; `PurchasePrice numeric(18,4) NN`; `RenovationCost numeric(18,4) NN`; `ConstructionCost numeric(18,4) NN`; `Taxes numeric(18,4) NN`; `NotaryCost numeric(18,4) NN`; `BrokerCost numeric(18,4) NN`; `FinancingCost numeric(18,4) NN`; `OperatingCost numeric(18,4) NN`; `ContingencyReserve numeric(18,4) NN`; `ExpectedRevenue numeric(18,4) NN`; `ExpectedProfit numeric(18,4) NN`; `TotalProjectCost numeric(18,4) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE)
- **الفهارس:** `IX_InvestmentProjectFinancials_InvestmentProjectId: USING btree ("InvestmentProjectId")`

### InvestmentProjects

- **PK:** PRIMARY KEY ("Id") · أعمدة: 30 · CHECK/EXCLUDE: 0 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `OwnerUserId uuid NN`; `Title varchar(200) NN`; `ShortDescription varchar(300)`; `Description varchar(8000) NN`; `ProjectType varchar(30) NN`; `Status varchar(20) NN`; `RejectionReason varchar(1000)`; `RiskLevel varchar(20)`; `TargetAmount numeric(18,4) NN`; `MinimumInvestment numeric(18,4) NN`; `MaximumInvestment numeric(18,4)`; `Currency varchar(3) NN`; `InvestmentTermMonths int4 NN`; `ExpectedReturnMin numeric(9,4) NN`; `ExpectedReturnMax numeric(9,4) NN`; `RaisedAmount numeric(18,4) NN`; `StartDate date`; `EndDate date`; `ScheduledPublishAt timestamp`; `PublishedAt timestamp`; `ClosedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** OwnerUserId → UserAccounts (RESTRICT); PropertyId → Properties (RESTRICT)
- **يُشار إليه من:** InvestmentDocuments, InvestmentInterests, InvestmentProjectFinancials, InvestmentRiskAssessments, InvestmentUpdates, InvestmentWatchlistItems
- **الفهارس:** `IX_InvestmentProjects_EndDate: USING btree ("EndDate")`; `IX_InvestmentProjects_OwnerUserId: USING btree ("OwnerUserId")`; `IX_InvestmentProjects_ProjectType: USING btree ("ProjectType")`; `IX_InvestmentProjects_PropertyId: USING btree ("PropertyId")`; `IX_InvestmentProjects_StartDate: USING btree ("StartDate")`; `IX_InvestmentProjects_Status: USING btree ("Status")`

### InvestmentRiskAssessments

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InvestmentProjectId uuid NN`; `RiskLevel varchar(20) NN`; `MarketRisk varchar(20) NN`; `LiquidityRisk varchar(20) NN`; `ProjectRisk varchar(20) NN`; `FinancingRisk varchar(20) NN`; `DeveloperRisk varchar(20) NN`; `RiskScore int4 NN`; `RiskSummary varchar(4000) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE)
- **الفهارس:** `IX_InvestmentRiskAssessments_InvestmentProjectId: USING btree ("InvestmentProjectId")`

### InvestmentUpdates

- **PK:** PRIMARY KEY ("Id") · أعمدة: 13 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `InvestmentProjectId uuid NN`; `Title varchar(200) NN`; `Content varchar(8000) NN`; `UpdateType varchar(30) NN`; `PublishedAt timestamp NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE)
- **الفهارس:** `IX_InvestmentUpdates_InvestmentProjectId_PublishedAt: USING btree ("InvestmentProjectId", "PublishedAt")`

### InvestmentWatchlistItems

- **PK:** PRIMARY KEY ("Id") · أعمدة: 4 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserId uuid NN`; `InvestmentProjectId uuid NN`; `CreatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** InvestmentProjectId → InvestmentProjects (CASCADE); UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_InvestmentWatchlistItems_InvestmentProjectId: USING btree ("InvestmentProjectId")`; `IX_InvestmentWatchlistItems_UserId_InvestmentProjectId: USING btree ("UserId", "InvestmentProjectId")`

## التسويق والنمو والتوزيع الاجتماعي

### DistributionRules

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 0 · فهارس غير PK: 6 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Name varchar(200) NN`; `Description varchar(1000)`; `ProvinceId int4`; `PropertyTypeId int4`; `TransactionType varchar(20)`; `SocialAccountId uuid NN`; `Priority int4 NN`; `IsActive bool NN`; `IsArchived bool NN`; `StartAt timestamp`; `EndAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** PropertyTypeId → PropertyTypes (RESTRICT); ProvinceId → Governorates (RESTRICT); SocialAccountId → SocialAccounts (RESTRICT)
- **يُشار إليه من:** SocialPublications
- **الفهارس:** `IX_DistributionRules_IsActive_IsArchived: USING btree ("IsActive", "IsArchived")`; `IX_DistributionRules_Priority: USING btree ("Priority")`; `IX_DistributionRules_PropertyTypeId: USING btree ("PropertyTypeId")`; `IX_DistributionRules_ProvinceId: USING btree ("ProvinceId")`; `IX_DistributionRules_SocialAccountId: USING btree ("SocialAccountId")`; `IX_DistributionRules_TransactionType: USING btree ("TransactionType")`

### DistributionRuns

- **PK:** PRIMARY KEY ("Id") · أعمدة: 17 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `TriggerType varchar(20) NN`; `Status varchar(20) NN`; `StartedAt timestamp`; `CompletedAt timestamp`; `MatchedRuleCount int4 NN`; `PublicationsCreatedCount int4 NN`; `SkippedCount int4 NN`; `ResultReason varchar(200)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (RESTRICT)
- **يُشار إليه من:** SocialPublications
- **الفهارس:** `IX_DistributionRuns_CreatedAt: USING btree ("CreatedAt")`; `IX_DistributionRuns_PropertyId: USING btree ("PropertyId")`; `IX_DistributionRuns_Status: USING btree ("Status")`; `IX_DistributionRuns_TriggerType: USING btree ("TriggerType")`

### GrowthEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 11 · CHECK/EXCLUDE: 1 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id int8 NN`; `Name varchar(48) NN`; `OccurredAt timestamp NN`; `UserId uuid`; `PropertyId uuid`; `SubjectId uuid`; `IdempotencyKey varchar(160) NN`; `CorrelationId varchar(64)`; `Source varchar(64)`; `Medium varchar(64)`; `Campaign varchar(64)`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (SET NULL)
- **الفهارس:** `IX_GrowthEvents_IdempotencyKey: USING btree ("IdempotencyKey")`; `IX_GrowthEvents_Name_OccurredAt: USING btree ("Name", "OccurredAt")`; `IX_GrowthEvents_UserId_OccurredAt: USING btree ("UserId", "OccurredAt") WHERE ("UserId" IS NOT NULL)`

### Leads

- **PK:** PRIMARY KEY ("Id") · أعمدة: 15 · CHECK/EXCLUDE: 0 · فهارس غير PK: 5 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `FullName varchar(150) NN`; `Phone varchar(30) NN`; `City varchar(100) NN`; `UserType varchar(30) NN`; `Notes varchar(1000)`; `Source varchar(60) NN`; `Campaign varchar(120)`; `OfferId uuid`; `IpAddress varchar(512)`; `Status varchar(20) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** OfferId → Offers (RESTRICT)
- **يُشار إليه من:** MarketingEvents, SurveyResponses
- **الفهارس:** `IX_Leads_CreatedAt: USING btree ("CreatedAt")`; `IX_Leads_OfferId: USING btree ("OfferId")`; `IX_Leads_Source: USING btree ("Source")`; `IX_Leads_Status: USING btree ("Status")`; `IX_Leads_UserType: USING btree ("UserType")`

### MarketingEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 12 · CHECK/EXCLUDE: 0 · فهارس غير PK: 5 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `EventType varchar(20) NN`; `Source varchar(60) NN`; `Campaign varchar(120)`; `SessionId varchar(64)`; `Path varchar(300)`; `LeadId uuid`; `OfferId uuid`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** LeadId → Leads (RESTRICT); OfferId → Offers (RESTRICT)
- **الفهارس:** `IX_MarketingEvents_CreatedAt: USING btree ("CreatedAt")`; `IX_MarketingEvents_EventType_CreatedAt: USING btree ("EventType", "CreatedAt")`; `IX_MarketingEvents_LeadId: USING btree ("LeadId")`; `IX_MarketingEvents_OfferId: USING btree ("OfferId")`; `IX_MarketingEvents_SessionId: USING btree ("SessionId")`

### NewsletterConsentEvents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `SubscriptionId uuid NN`; `Type varchar(24) NN`; `OccurredAtUtc timestamp NN`; `Source varchar(16) NN`; `Method varchar(32) NN`; `PolicyVersion varchar(64)`; `Language varchar(8)`
- **مفاتيح أجنبية صادرة:** SubscriptionId → NewsletterSubscriptions (CASCADE)
- **الفهارس:** `IX_NewsletterConsentEvents_SubscriptionId_OccurredAtUtc: USING btree ("SubscriptionId", "OccurredAtUtc")`

### NewsletterSubscriptions

- **PK:** PRIMARY KEY ("Id") · أعمدة: 14 · CHECK/EXCLUDE: 0 · فهارس غير PK: 5 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `Email varchar(254)`; `EmailHash varchar(64) NN`; `UserId uuid`; `Status varchar(16) NN`; `Language varchar(8) NN`; `PolicyVersion varchar(64) NN`; `RequestedAtUtc timestamp NN`; `ConfirmedAtUtc timestamp`; `UnsubscribedAtUtc timestamp`; `EmailErasedAtUtc timestamp`; `ConfirmationTokenHash varchar(64)`; `ConfirmationExpiresAtUtc timestamp`; `UnsubscribeToken varchar(64) NN`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (SET NULL)
- **يُشار إليه من:** NewsletterConsentEvents
- **الفهارس:** `IX_NewsletterSubscriptions_ConfirmationTokenHash: USING btree ("ConfirmationTokenHash")`; `IX_NewsletterSubscriptions_EmailHash: USING btree ("EmailHash")`; `IX_NewsletterSubscriptions_Status_UnsubscribedAtUtc: USING btree ("Status", "UnsubscribedAtUtc")`; `IX_NewsletterSubscriptions_UnsubscribeToken: USING btree ("UnsubscribeToken")`; `IX_NewsletterSubscriptions_UserId: USING btree ("UserId")`

### ReferralCodes

- **PK:** PRIMARY KEY ("UserId") · أعمدة: 3 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `UserId uuid NN`; `Code bpchar(8) NN`; `CreatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_ReferralCodes_Code: USING btree ("Code")`

### Referrals

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 2 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `ReferrerUserId uuid NN`; `ReferredUserId uuid NN`; `Code bpchar(8) NN`; `Status int4 NN`; `CreatedAt timestamp NN`; `DecidedAt timestamp`; `Reason varchar(300)`; `RewardedAt timestamp`; `RewardedByUserId uuid`
- **مفاتيح أجنبية صادرة:** ReferredUserId → UserAccounts (CASCADE); ReferrerUserId → UserAccounts (CASCADE)
- **الفهارس:** `IX_Referrals_Pending: USING btree ("CreatedAt") WHERE ("Status" = 1)`; `IX_Referrals_ReferredUserId: USING btree ("ReferredUserId")`; `IX_Referrals_ReferrerUserId_Status: USING btree ("ReferrerUserId", "Status")`

### SocialAccounts

- **PK:** PRIMARY KEY ("Id") · أعمدة: 18 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `SocialChannelId uuid NN`; `Platform varchar(20) NN`; `DisplayName varchar(150) NN`; `ExternalAccountId varchar(200) NN`; `Status varchar(30) NN`; `AccountType varchar(30) NN`; `GovernorateId int4`; `CredentialReference varchar(1024)`; `ConnectedAt timestamp`; `DisconnectedAt timestamp`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **مفاتيح أجنبية صادرة:** GovernorateId → Governorates (RESTRICT); SocialChannelId → SocialChannels (RESTRICT)
- **يُشار إليه من:** DistributionRules, SocialPublications
- **الفهارس:** `IX_SocialAccounts_GovernorateId: USING btree ("GovernorateId")`; `IX_SocialAccounts_Platform_ExternalAccountId: USING btree ("Platform", "ExternalAccountId")`; `IX_SocialAccounts_SocialChannelId: USING btree ("SocialChannelId")`; `IX_SocialAccounts_Status: USING btree ("Status")`

### SocialChannels

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 0 · فهارس غير PK: 1 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Platform varchar(20) NN`; `Name varchar(100) NN`; `Status varchar(20) NN`; `ConfigurationVersion varchar(50)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **يُشار إليه من:** SocialAccounts
- **الفهارس:** `IX_SocialChannels_Platform: USING btree ("Platform")`

### SocialMediaAssets

- **PK:** PRIMARY KEY ("Id") · أعمدة: 20 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `PublicationId uuid`; `Platform varchar(20) NN`; `AssetType varchar(30) NN`; `TemplateId varchar(100) NN`; `TemplateVersion int4 NN`; `FileUrl varchar(2000) NN`; `StorageKey varchar(300) NN`; `Width int4 NN`; `Height int4 NN`; `MimeType varchar(100) NN`; `FileSizeBytes int8 NN`; `Checksum varchar(64) NN`; `Status varchar(20) NN`; `ErrorMessage varchar(500)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PropertyId → Properties (RESTRICT); PublicationId → SocialPublications (RESTRICT)
- **يُشار إليه من:** SocialPostContents
- **الفهارس:** `IX_SocialMediaAssets_Checksum: USING btree ("Checksum")`; `IX_SocialMediaAssets_PropertyId_Platform_AssetType_TemplateId_~: USING btree ("PropertyId", "Platform", "AssetType", "TemplateId", "TemplateVersion", "Checksum")`; `IX_SocialMediaAssets_PublicationId: USING btree ("PublicationId")`; `IX_SocialMediaAssets_TemplateId: USING btree ("TemplateId")`

### SocialPostContents

- **PK:** PRIMARY KEY ("Id") · أعمدة: 19 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PublicationId uuid NN`; `Title varchar(300) NN`; `Body varchar(10000) NN`; `ImageUrl varchar(2000) NN`; `TargetUrl varchar(2000) NN`; `Hashtags varchar(1000) NN`; `Language varchar(5) NN`; `Platform varchar(20) NN`; `ContentVersion int4 NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `SocialMediaAssetId uuid`; `ReviewNote varchar(500)`; `ReviewStatus varchar(20) NN`; `ReviewedAt timestamp`; `ReviewedByUserId uuid`
- **مفاتيح أجنبية صادرة:** PublicationId → SocialPublications (CASCADE); SocialMediaAssetId → SocialMediaAssets (SET NULL)
- **الفهارس:** `IX_SocialPostContents_PublicationId: USING btree ("PublicationId")`; `IX_SocialPostContents_SocialMediaAssetId: USING btree ("SocialMediaAssetId")`

### SocialPublicationDeadLetters

- **PK:** PRIMARY KEY ("Id") · أعمدة: 15 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PublicationId uuid NN`; `SocialAccountId uuid NN`; `Platform varchar(20) NN`; `LastErrorCode varchar(30) NN`; `LastErrorMessage varchar(500) NN`; `Attempts int4 NN`; `FailedAt timestamp NN`; `ResolvedAt timestamp`; `ResolvedByUserId uuid`; `ResolutionNote varchar(500)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** PublicationId → SocialPublications (RESTRICT)
- **الفهارس:** `IX_SocialPublicationDeadLetters_FailedAt: USING btree ("FailedAt")`; `IX_SocialPublicationDeadLetters_PublicationId: USING btree ("PublicationId")`; `IX_SocialPublicationDeadLetters_ResolvedAt: USING btree ("ResolvedAt")`

### SocialPublicationStatusHistories

- **PK:** PRIMARY KEY ("Id") · أعمدة: 10 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `SocialPublicationId uuid NN`; `FromStatus varchar(20)`; `ToStatus varchar(20) NN`; `ChangedByUserId uuid`; `Note varchar(500)`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** SocialPublicationId → SocialPublications (RESTRICT)
- **الفهارس:** `IX_SocialPublicationStatusHistories_CreatedAt: USING btree ("CreatedAt")`; `IX_SocialPublicationStatusHistories_SocialPublicationId: USING btree ("SocialPublicationId")`

### SocialPublications

- **PK:** PRIMARY KEY ("Id") · أعمدة: 31 · CHECK/EXCLUDE: 0 · فهارس غير PK: 11 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `PropertyId uuid NN`; `SocialAccountId uuid NN`; `Status varchar(20) NN`; `ScheduledAt timestamp`; `StartedAt timestamp`; `PublishedAt timestamp`; `FailedAt timestamp`; `CancelledAt timestamp`; `ExternalPostId varchar(200)`; `ExternalPostUrl varchar(2000)`; `ErrorCode varchar(30)`; `ErrorMessage varchar(500)`; `RetryCount int4 NN`; `MaxRetryCount int4 NN`; `LastRetryAt timestamp`; `NextRetryAt timestamp`; `UtmSource varchar(60) NN`; `UtmMedium varchar(60) NN`; `UtmCampaign varchar(60) NN`; `UtmContent varchar(80) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`; `DistributionRuleId uuid`; `DistributionRunId uuid`; `LeaseUntil timestamp`
- **مفاتيح أجنبية صادرة:** DistributionRuleId → DistributionRules (RESTRICT); DistributionRunId → DistributionRuns (RESTRICT); PropertyId → Properties (RESTRICT); SocialAccountId → SocialAccounts (RESTRICT)
- **يُشار إليه من:** SocialMediaAssets, SocialPostContents, SocialPublicationDeadLetters, SocialPublicationStatusHistories
- **الفهارس:** `IX_SocialPublications_CreatedAt: USING btree ("CreatedAt")`; `IX_SocialPublications_DistributionRuleId: USING btree ("DistributionRuleId")`; `IX_SocialPublications_DistributionRunId: USING btree ("DistributionRunId")`; `IX_SocialPublications_NextRetryAt: USING btree ("NextRetryAt")`; `IX_SocialPublications_PropertyId: USING btree ("PropertyId")`; `IX_SocialPublications_PropertyId_SocialAccountId: USING btree ("PropertyId", "SocialAccountId") WHERE (("DistributionRuleId" IS NOT NULL) AND (("Status")::text <> 'Cancelled'::text))`; `IX_SocialPublications_ScheduledAt: USING btree ("ScheduledAt")`; `IX_SocialPublications_SocialAccountId: USING btree ("SocialAccountId")`; `IX_SocialPublications_Status_LeaseUntil: USING btree ("Status", "LeaseUntil")`; `IX_SocialPublications_UtmCampaign: USING btree ("UtmCampaign")`; `IX_SocialPublications_UtmSource: USING btree ("UtmSource")`

### SurveyResponses

- **PK:** PRIMARY KEY ("Id") · أعمدة: 20 · CHECK/EXCLUDE: 0 · فهارس غير PK: 4 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `LeadId uuid`; `WillingnessToPay varchar(10)`; `PreferredPaymentModel varchar(30)`; `ExpectedMonthlyPriceUsd numeric(10,2)`; `ExpectedPerListingPriceUsd numeric(10,2)`; `AcceptableCommissionPercent numeric(5,2)`; `MostImportantFeature varchar(300)`; `BiggestProblem varchar(500)`; `SubscriptionBlocker varchar(500)`; `WantsTrialBeforePaying bool`; `TeamSize int4`; `PropertyCount int4`; `UsesSimilarToolCurrently bool`; `SimilarToolName varchar(150)`; `Source varchar(60) NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`
- **مفاتيح أجنبية صادرة:** LeadId → Leads (RESTRICT)
- **الفهارس:** `IX_SurveyResponses_CreatedAt: USING btree ("CreatedAt")`; `IX_SurveyResponses_LeadId: USING btree ("LeadId")`; `IX_SurveyResponses_PreferredPaymentModel: USING btree ("PreferredPaymentModel")`; `IX_SurveyResponses_WillingnessToPay: USING btree ("WillingnessToPay")`

## الذكاء الاصطناعي

### AiConversations

- **PK:** PRIMARY KEY ("Id") · أعمدة: 8 · CHECK/EXCLUDE: 1 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserAccountId uuid NN`; `Title varchar(120)`; `Language varchar(5) NN`; `MessageCount int4 NN`; `CreatedAt timestamp NN`; `LastMessageAt timestamp NN`; `ExpiresAt timestamp NN`
- **مفاتيح أجنبية صادرة:** UserAccountId → UserAccounts (CASCADE)
- **يُشار إليه من:** AiMessages
- **الفهارس:** `IX_AiConversations_ExpiresAt: USING btree ("ExpiresAt")`; `IX_AiConversations_UserAccountId_LastMessageAt: USING btree ("UserAccountId", "LastMessageAt")`

### AiMessages

- **PK:** PRIMARY KEY ("Id") · أعمدة: 9 · CHECK/EXCLUDE: 1 · فهارس غير PK: 2 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `ConversationId uuid NN`; `Role int2 NN`; `Content varchar(4000) NN`; `PayloadJson varchar(16000)`; `Status int2 NN`; `ClientMessageId uuid`; `Rating int2`; `CreatedAt timestamp NN`
- **مفاتيح أجنبية صادرة:** ConversationId → AiConversations (CASCADE)
- **الفهارس:** `IX_AiMessages_ConversationId_ClientMessageId: USING btree ("ConversationId", "ClientMessageId") WHERE ("ClientMessageId" IS NOT NULL)`; `IX_AiMessages_ConversationId_CreatedAt: USING btree ("ConversationId", "CreatedAt")`

### AiUsageDays

- **PK:** PRIMARY KEY ("SubjectKey", "Day") · أعمدة: 3 · CHECK/EXCLUDE: 1 · فهارس غير PK: 1 · حذف ناعم: لا
- **الأعمدة:** `SubjectKey varchar(80) NN`; `Day date NN`; `Messages int4 NN`
- **الفهارس:** `IX_AiUsageDays_Day: USING btree ("Day")`

## التشغيل والتدقيق

### AppReleases

- **PK:** PRIMARY KEY ("Id") · أعمدة: 17 · CHECK/EXCLUDE: 0 · فهارس غير PK: 2 · حذف ناعم: نعم
- **الأعمدة:** `Id uuid NN`; `Platform varchar(20) NN`; `Version varchar(20) NN`; `MinimumSupportedVersion varchar(20) NN`; `StoreUrl varchar(2048)`; `ReleaseNotesAr varchar(4000)`; `ReleaseNotesEn varchar(4000)`; `ReleaseNotesDe varchar(4000)`; `ReleaseDate timestamp NN`; `IsEnabled bool NN`; `CreatedAt timestamp NN`; `UpdatedAt timestamp NN`; `IsDeleted bool NN`; `DeletedAt timestamp`; `CreatedByUserId uuid`; `UpdatedByUserId uuid`; `DeletedByUserId uuid`
- **الفهارس:** `IX_AppReleases_Platform_IsEnabled: USING btree ("Platform", "IsEnabled")`; `IX_AppReleases_Platform_Version: USING btree ("Platform", "Version") WHERE (("IsEnabled" = true) AND ("IsDeleted" = false))`

### AuditLogs

- **PK:** PRIMARY KEY ("Id") · أعمدة: 7 · CHECK/EXCLUDE: 0 · فهارس غير PK: 3 · حذف ناعم: لا
- **الأعمدة:** `Id uuid NN`; `UserId uuid`; `Action varchar(100) NN`; `IpAddress varchar(64)`; `Timestamp timestamp NN`; `OldValue text`; `NewValue text`
- **مفاتيح أجنبية صادرة:** UserId → UserAccounts (SET NULL)
- **الفهارس:** `IX_AuditLogs_Action: USING btree ("Action")`; `IX_AuditLogs_Timestamp: USING btree ("Timestamp")`; `IX_AuditLogs_UserId: USING btree ("UserId")`

### __EFMigrationsHistory

- **PK:** PRIMARY KEY ("MigrationId") · أعمدة: 2 · CHECK/EXCLUDE: 0 · فهارس غير PK: 0 · حذف ناعم: لا
- **الأعمدة:** `MigrationId varchar(150) NN`; `ProductVersion varchar(32) NN`
