# Regional administration

A province administrator (`ProvinceAdmin`) supervises exactly one governorate. Central administration (`Admin`) assigns, transfers, suspends and revokes them, can decide everywhere, and is the only place for whatever no governorate handles. Everything ships switched off (`RegionalAdministration:*` = `false`).

Decisions and open questions: [decisions.md](decisions.md). First appointment and lost second factor: [access-runbook.md](access-runbook.md). Retention: [retention.md](retention.md).

## Where things are

| Part | Place |
|---|---|
| Entities and state machines | `HudhudNestApi.Domain/Administration` |
| Permission catalogue, error codes, reason codes, options | `HudhudNestApi.Application/Administration/AdminScope.cs` |
| Scope resolver, decision engine, restrictions, conflict check, reader | `HudhudNestApi.Infrastructure/Administration` |
| HTTP | `ProvincialController`, `AdminRegionalController`, `RegionalPermissionAttribute` |
| Schema | migrations `AddRegionalAdministration`, `ProtectRegionalHistory`, `AddAdministrativeAccessRequests` |
| Tests | `tests/HudhudNestApi.Integration.Tests/RegionalAdministration`, `RegionalSurfaceGuardTests` |

## Who may do what

A request passes seven checks, in this order: role in the database, active assignment, permission, second factor, scope, no conflict of interest, state of the resource. "Fresh" means the second factor was verified within ten minutes.

| Permission | Admin | ProvinceAdmin | Second factor |
|---|---|---|---|
| `offices.view`, `listings.view`, `reports.view`, `providers.view`, `decisions.view` | yes | own governorate | session |
| `offices.approve`, `offices.reject` | yes | own governorate, office still `Pending` | session |
| `offices.suspend`, `offices.reactivate` | yes | own governorate, never lifts a central suspension | fresh |
| `listings.review`, `listings.restore` | yes | own governorate, never lifts a central restriction | session |
| `listings.hide` | yes | own governorate | fresh |
| `reports.decide` | yes | own governorate; reopens only what was closed locally | session |
| `providers.decide` | yes | own governorate; never widens categories or service area | session |
| `providers.suspend` | yes | own governorate | fresh |
| `services.review` | yes | through the provider | session |
| `cases.refer` | central does not refer | own governorate | session |
| `jurisdiction.change`, `assignments.manage`, `decisions.reverse`, `providers.revoke`, `referrals.resolve` | yes | no | fresh |
| `assignments.view` | yes | no | session |
| Roles, accounts, plans, payments, phone numbers, email addresses | existing pages | no | |

## Which governorate counts

One source for each resource, read from its row at the moment of the decision. A resource without a governorate never matches a province and waits in the central queue.

| Resource | Source | Never used |
|---|---|---|
| Property | `Properties.GovernorateId` | the office's seat, the owner |
| Short stay | `ShortStayListings.GovernorateId` | the linked property |
| Office | `Agencies.GovernorateId` | branches, coverage areas |
| Provider, application | `HeadquartersGovernorateId` | service area (an empty one means "everywhere" and grants nothing) |
| Review of a service | through the provider | |
| Report, review case, restriction | through the resource | |
| Decision | `ResourceGovernorateId`, a snapshot for display | never authorizes a change |
| Person | none | `HomeGovernorateId` is a preference |

Three different things share the word "governorate":

1. **Declared.** What the owner typed. The API checks that area and district belong to it. It does not compare coordinates.
2. **Classified.** Set or changed by central administration (`classify`, `relocate`), with a decision.
3. **Jurisdiction.** The value in the row now, wherever it came from. The owner can no longer change it once a human restriction, a case under review, a referral or a serious open report exists. Every change leaves a `JurisdictionChanges` row.

A declared governorate is therefore **not verified**. Province pages say so, and a doubtful one is a reason to refer.

## States

```mermaid
stateDiagram-v2
  [*] --> Pending: assignments.create
  Pending --> Active: two central approvals, then the person enrols with the permit (governorate free, or replaced in the same transaction)
  Active --> Suspended: suspend, or a recovery is opened
  Suspended --> Active: reactivate, or the recovery is completed
  Active --> Replaced: another assignment activated
  Pending --> Revoked: revoke
  Active --> Revoked: revoke
  Suspended --> Revoked: revoke
```

An expired assignment keeps its status and grants nothing. The owner of an office cannot administer the governorate of that office: the server refuses the assignment, the activation, a later office of theirs in the governorate, and access itself if both ever exist.

```mermaid
stateDiagram-v2
  [*] --> AwaitingSecondApproval: first central administrator (recovery - access ends here)
  AwaitingSecondApproval --> Approved: another central administrator (old factor and sessions end, permit issued)
  Approved --> Completed: the person registers a new factor with the permit (sessions end again)
  AwaitingSecondApproval --> Cancelled: cancelled, assignment revoked
  Approved --> Cancelled: cancelled, assignment revoked, five wrong permits
```

An access request lapses after 72 hours without a second approval, the permit after 30 minutes. `CK_AccessRequest_TwoPeople` keeps the two approvers and the person apart in the database as well.

```mermaid
stateDiagram-v2
  [*] --> Open: risk, report, office suspended
  Open --> InReview: start (one reviewer)
  InReview --> Open: reviewer lost access
  Open --> Referred: refer
  InReview --> Referred: refer
  InReview --> Decided
  Referred --> Decided: central only
```

After a referral the governorate can take no further decision about the item: not on the case, not through hide, restore, suspend, approval, a report or a review.

### Restrictions of a listing

A listing is off the site exactly while at least one restriction is active.

| Authority | Imposed by | Lifted by |
|---|---|---|
| `Central` | an administrator, on either surface or the older admin pages | central |
| `Provincial` | the province administrator | the same governorate, or central |
| `System` | plan ended, account disabled | the same rule when its cause is gone; central when nothing else is left |

**Office rejected.** No new listing can be published for it or linked to it, a draft included. What was public before stays and is queued for review. Changing the state of an office never publishes anything.

**Office suspended.** Every public listing linked to it is hidden in the same transaction, in whatever governorate, by a `System` restriction with the reason `AGENCY_SUSPENDED`. `TR_*_OfficeNotSuspended_*` refuses to publish one meanwhile, whichever code tries. Investment projects the office offers leave the public pages for the same time and return with it, because nobody hid them one by one. When the suspension ends the restriction goes, the listing stays unpublished, and its owner publishes it again through the ordinary checks; any other restriction still stands.

The owner's own "unpublish" is not a restriction. It is remembered (`WasPublishedBefore`), so lifting the last restriction never publishes a draft or something its owner withdrew. Plan renewal lifts only the plan's own row.

## One decision, one transaction

```mermaid
sequenceDiagram
  participant C as Client
  participant G as RegionalPermission
  participant E as Decision engine
  participant DB as PostgreSQL
  C->>G: command, Idempotency-Key, expectedVersion
  G->>DB: role, assignment, second factor
  E->>DB: BEGIN; lock key; earlier decision with this key?
  E->>DB: advisory lock on the resource; assignment row FOR SHARE
  E->>DB: load the resource inside the scope (else 404)
  E->>DB: conflict of interest? referred? version?
  E->>DB: effect + decision + reason in one SaveChanges; COMMIT
  E-->>C: reference number, new version
  Note over E,DB: Conflict found: rollback, then a referral in its own transaction, then 403
```

- Lock order is fixed: key, governorate or person, resource. The listing is locked before its report.
- `expectedVersion` is PostgreSQL's `xmin` of the resource's row, sent with every detail and list row. A decision touches that row even if nothing on it changes, so an owner's edit loaded earlier fails too.
- The key belongs to one person and one exact request (SHA-256 of type, scope and body). Same key and same request: the stored answer. Anything else: 409 `IDEMPOTENCY_KEY_REUSED`.
- A referral that cannot be stored is logged as `CONFLICT_REFERRAL_NOT_STORED` (critical); the answer stays 403.
- Notifications and the general audit row come after the commit. Their failure does not undo a decision.

## Conflict of interest

| Code | Meaning |
|---|---|
| `LISTING_OWNER`, `LISTING_AGENT` | owns or represents the listing |
| `AGENCY_OWNER`, `AGENCY_MEMBER`, `SAME_AGENCY_OWNER` | owns, belongs to, or shares an office with a party |
| `PROVIDER_OWNER`, `PROVIDER_AGENCY` | the provider or its office |
| `REPORT_PARTY` | reported this listing, now or earlier, or is the one reported |
| `SERVICE_PARTY` | wrote the review |
| `REFERRAL_PAIR` | one brought the other to the platform |
| `INVESTMENT_PARTY` | involved in an investment project on the property |
| `PAST_INVITATION` | joined the office by invitation earlier, or invited someone on the other side |
| `EARLIER_REFERRAL` | was refused or stepped back before; closing the referral does not lift this |

Any relation refuses every kind of decision, rejection included, for a province administrator and for a central one. A central administrator's own item waits as a referral until another central administrator without a relation decides. If there is none, it stays where it is until a substitute is appointed. The older admin endpoints apply the same rule, payments, refunds, subscriptions, investments, service requests, leads and referral rewards included: `[RefusesConflict]` names what the id stands for, or the handler checks. `CentralConflictCoverageTests` fails when a changing admin endpoint has neither the check nor a stated reason. On endpoints that owners use as well, an administrator who is the owner acts as one.

This part has no switch: it holds from the moment the API is deployed. With a single central administrator, that person's own listings, payments and office can then not be handled on the admin pages.

**Not detected:** family, cash, unregistered partners, a former owner of an office, a shared phone number or email address (needs a privacy decision). The test `CI-05` documents the gap.

## Switching it on and off

| Setting | Effect when `true` |
|---|---|
| `Enabled` | province surface exists, assignments can be activated |
| `OfficeApprovalRequired` | new offices wait and must name their governorate |
| `RiskCasesEnabled` | cases open automatically |
| `ProviderHeadquartersRequired` | applications without a headquarters are refused; needs app versions that send it |
| `AdminRoleSecondApprovalRequired` | the role `Admin` takes two central administrators; independent of `Enabled`, see ADR-8 |

Order: Migrator, API, web, then `Enabled`, then the first assignment by [access-runbook.md](access-runbook.md). The next three follow one at a time. `AdminRoleSecondApprovalRequired` needs two active administrators who have both held the role for seven days, and a page that shows a waiting request; switch it on before the first real assignment.

**Rollback.** Switching `Enabled` off stops every provincial permission at the next request and keeps all restrictions. The previous API version runs on the new schema; what it takes down or brings back is recognised later. Running `Down` on the migrations deletes the decision history, so it is an option only before the first real decision.

## Rejected alternatives

- Governorate in a token claim: it would outlive a revocation.
- A role per governorate, or a permission table: a second way to escalate, for two roles.
- Copying the governorate into cases and reports: every copy can become outdated and open a hole.
- Scope check in controllers only: `AdminScope` is a required argument, so forgetting it does not compile, and `RegionalSurfaceGuardTests` fails the build for a route without a permission.
