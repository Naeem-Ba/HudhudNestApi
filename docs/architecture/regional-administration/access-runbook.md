# First appointment and lost second factor

For central administrators. Two of them take part, each with their own account and their own second factor. Neither is the person concerned, neither is related to them, and neither uses the other's account. Both have been central administrators for at least seven days; the software refuses the approval before that.

**Status:** the software enforces the two approvals, the permit and the record. The identity check happens between people, so this text has to be adopted by the owner before the first real assignment. Until then `RegionalAdministration:Enabled` stays `false`.

## What counts as an identity check

At least one of these, done by each approver separately:

| Method in the form | What it means |
|---|---|
| In person | You meet the person and look at the original document. |
| Call back to a number known before | You call a number that was on file **before** this request, from a source other than the account: the contract, the staff list, an earlier meeting. You ask two things that are not on the platform. |
| Known third party | Someone you already know in that role, such as the employer or a chamber, confirms it over contact details you looked up yourself. |

Not enough on its own: a video call with an ID picture, a message from the account, a number or address the caller gives you, knowledge of data that is on the platform.

Keep the check in the office's own record: date, who checked, method, source, result. The form takes only the **reference** of that record. Do not type an ID number and do not store a picture of a document in the platform.

## First appointment

1. Administrator 1 proposes the person (`Assignments`, `Propose`). The assignment is `Pending` and gives nothing.
2. Administrator 1 checks the identity and chooses `Request activation`.
3. Administrator 2 checks the identity independently, opens `Two-person approvals` and approves. The page shows a code once.
4. Administrator 2 gives the code to the person over the channel that was checked. Not by a message to the account, and not together with the link.
5. The person signs in, opens the verification page, enters the code, adds the key to an authenticator app and confirms. All their sessions end.
6. The person saves the recovery codes, signs in again and enters a code from the app. The assignment is active.

The code works for 30 minutes and once. After five wrong attempts the request ends. If the code is lost or late, cancel the request and start again at step 2.

## Lost phone or second factor

1. The request comes in over a documented channel: in person, a support ticket, a phone call, a letter. **Never** from a session of the account concerned.
2. Administrator 1 checks the identity and chooses `Request two-step recovery`. From this moment the assignment is suspended, the old factor and its recovery codes are void, and every session and refresh token has ended.
3. Administrator 2 checks independently and approves. Steps 4 to 6 above follow; the assignment comes back when the new factor is registered.
4. The person gets an e-mail when access ends and when it returns, at the address confirmed earlier. If the page says that there is no confirmed address, administrator 2 tells them over the checked channel.

If anything about the request looks wrong, do step 2 all the same: it closes the access. Then leave the request unapproved and look into it.

If one administrator is not available, nothing happens until another is. That is intended. A cancelled or lapsed recovery leaves the assignment suspended; a new recovery brings it back, unless it had been suspended for another reason before.

A recovery code from enrolment is only for the moment when the phone is not at hand. It does not replace this procedure when the device is lost.

## Before the first real assignment

- [ ] At least three central administrators with a second factor, so that one can be absent or have an interest.
- [ ] The owner has adopted this text, and both approvers have read it.
- [ ] A place for the records of the checks, with access for the approvers only and a retention period ([retention.md](retention.md)).
- [ ] One rehearsal of each path with a test account on an isolated environment: appointment, lost phone, wrong code five times, lapsed code.
- [ ] Granting the role `Admin` is limited by agreement until the open question in ADR-8 is decided.

## What is recorded

`access.request`, `access.approve`, `access.cancel`, `access.complete`, with both approvers, method, channel, reasons and time, in `AdministrativeDecisions`. PostgreSQL refuses to change or delete these rows. The code itself is stored nowhere. The owner of the database tables could still disable this protection (ADR-5).
