# Accepted deviations from ENGINEERING_STANDARDS.md

Each entry has a reason and an owner. Remove an entry when the deviation is fixed. Added 2026-12-17 from the engineering standards audit (`ENG-` ids).

| Deviation | Where | Reason | Owner |
|---|---|---|---|
| `DbContext` used directly in controllers | `OperationalController`, `ObservabilitySyntheticController`, `StagingTestSupportController` | Health, synthetic-check and staging test-support endpoints need the database connection itself, not a use case | Naeem |
| SHA-1 hash of the password | `HudhudNestApi.Application/Auth/Services/PasswordSecurityService.cs` | The HaveIBeenPwned range API (k-anonymity) is defined over SHA-1. The analyzer warning for weak hashing gets a justified suppression when analyzer gates are turned on (ENG-011) | Naeem |
| Large existing files that may not grow without a written reason | `NotificationService.cs` (1343 lines), `PropertyRepository.cs` (981), `Property.cs` (924), `AgenciesController.cs` (861), `UserAccount.cs` (846), `LocationAdminService.cs` (779) | Grew by feature over time; splitting only to satisfy a number is not wanted (ENG-007) | Naeem |
| Direct `DateTime.UtcNow` / `DateTimeOffset.UtcNow` | About 430 call sites in Application, Domain and Infrastructure | Historical; new code uses `TimeProvider`/`IClock` (ENG-008) | Naeem |
| Public setters on rule-bearing domain properties | `Property.Status`, `Property.ExpiresAt` | Changing them touches EF mapping and callers; analysis comes first (ENG-009) | Naeem |
| Temporary vulnerability waivers | `ci/vulnerability-exceptions.json` | Each waiver carries its own expiry date | Naeem |
