# Retention of administrative records

**Status: proposal.** The owner decided on 2026-12-24 that nothing is kept without limit and that a lawyer reviews this before Production. The periods are starting points for that review, not legal advice. Today nothing here is deleted automatically (D-9). **Gate: no activation in Production before the table is confirmed.**

## Principle

Two things are kept apart: the **trace** of a decision (reference, action, codes, governorate, time, kind of actor) and the **personal content** around it (free text, names behind identifiers, evidence references). The trace answers "what was decided and why" for a long time. The content goes when its purpose ends.

## Categories

| Data | Where | Purpose | Proposed period | At the end |
|---|---|---|---|---|
| Decision trace | `AdministrativeDecisions` | complaints, legal claims, accountability | 5 years after the decision | review, then delete or make anonymous |
| Free text of a reason | `AdministrativeDecisionReasons.ReasonText` | explaining the decision | 2 years after the decision, or 1 year after the last reversal, whichever is later | blank it; the trigger allows exactly this |
| States before and after | `PreviousState`, `NewState` | reversing, proving | as the trace | they hold identifiers and codes, no names or contact data (`AU-03`) |
| Assignments and their interests | `AdministrativeAssignments` | who was responsible when | 5 years after the end | remove the interests, keep person, governorate, dates |
| Access requests and references of checks | `AdministrativeAccessRequests` | proof of the two approvals | 2 years after the end of the assignment | blank both references, keep approvers and dates |
| Permit hash | same | checking the code | not needed after the request ended | blank |
| Conflict referrals | `ConflictOfInterestReferrals` | impartiality | 2 years after closing | delete; an open relation is found again from the data itself |
| Moderation cases and risk signals | `ModerationCases` | work queue, patterns | 1 year after closing | delete |
| Changes of governorate | `JurisdictionChanges` | whose item it was | as the trace | as the trace |
| Restrictions | `AdministrativeRestrictions` | effect on the listing | while active, then 2 years | delete with the listing or after the period |
| Records of identity checks | outside the platform | proof of the check | 1 year after the end of the assignment | destroy |
| General audit log | `AuditLogs` | security, operations | 365 days, as today; regional entries exempt | existing job |

## Legal hold

A complaint, a legal claim, a request of an authority or an open investigation stops every deletion for the items concerned. A hold names the items, the reason, who set it, and a date for the next look, at most six months ahead. Two central administrators lift it.

## Requests from a person

- Access: the decisions about their own listings, office or profile, without the names of others.
- Deletion of the account: the account goes, the trace stays with an identifier that leads to no person any more. Free text is searched for the name and blanked.
- Correction: a decision is not rewritten. A new one follows or reverses it.

## Still to build, after the review

1. A job that applies the confirmed periods, off by default, with a dry run that only counts.
2. A table for holds that the job reads first.
3. A database function for blanking the fields above. The triggers must keep refusing every other change, and the job must not run with the rights of the table owner.

## Questions for the lawyer

1. Which law applies to the operator and to people in Syria and abroad, and which period follows for complaints and claims?
2. Is a legitimate interest enough for five years of decision traces about private persons?
3. May the note that a person is related to an item be kept, and for how long?
4. Which information does a person have to receive when a decision is made about them?
5. Do the assignments of administrators need a contract clause about these records?
