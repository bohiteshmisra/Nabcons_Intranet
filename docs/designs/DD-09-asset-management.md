# DD-09: Asset management (release 1.8.0)

**Status:** as built. **Baseline:** release 1.7.0, schema 8. The platform rules (offline, CSP, audit, additive migrations) and the patterns of DD-08 (grants held in the module, one transaction per action, `RowVersion`, append-only trail) apply. Paths are relative to `src/NabconsIntranet/`.

## 1. Problem
Assets were kept in a workbook exported from the ERP: 389 rows, holders as names only, 179 with no holder, 10 owned by NABARD. Nobody could say who holds an asset, what is free to issue, or who approved it. **The ERP stays the financial book of record**; the portal holds custody, location, condition and approvals. ERP values are shown for reference; depreciation is not calculated.

## 2. Decisions
The owner asked for the module to be built and released without answering the open questions first, so each has a safe default that can be changed on a page.

| # | Decision | Where to change it |
|---|---|---|
| A1 | **Sanction limits are not guessed.** No approval rule is shipped. Purchase, paid repair, loss and disposal stop with a clear message until the Administrator adds a rule. Issue from stock needs no rule. | Assets → Settings → Approval rules |
| A2 | **ITC is the Information Technology Group**, a vertical, like BDU for Business Leads. Default: the vertical named `ITC`, else `Information Technology Group` (v1.8.1). If none matches, nobody has the right and the Administrator is warned. | Assets → Access |
| A3 | ITC members add for all offices. They cannot issue or approve through this right. | — |
| A4 | The raiser chooses the recommending officer (Approver role), as in the Requests module. | — |
| A5 | Whether Finance checks the budget is part of each approval rule. | Approval rules |
| A6 | Site code `JNK` has no proposed office (Jammu or Srinagar). The Administrator chooses. | Settings → Site codes |
| A7 | No replacement age and no minimum stock are set. | Settings → Asset types |
| A8 | New tags come from the ERP. Until then an asset has a reference `TMP-00001`. | Correct details |
| A9 | Return to the store and transfer between offices are **custodian actions recorded in the asset's trail**, not numbered approval requests. | — |
| A10 | An imported "Disposal requested" is only a status. It counts as approved only after a disposal request is sanctioned in the portal. | Assets → Disposal |

## 3. Assets and custody (`Data/AssetRegister.cs`)
- **Status:** In stock, Reserved, Issued awaiting acknowledgement, Issued, Shared use, In transit, Under repair, Out of service, To verify, Disposal requested, Disposed, Lost, Untraceable, Cancelled. **Condition** is separate: Working, Needs repair, Not working, Not recorded.
- **Free to issue** = In stock **and** Working **and** on no open request. Defined once in code (`Asset.Free`) and once in SQL (`AssetRepository.FreeSql`).
- `Change()` is the only method that alters status, condition, office or holder. It writes one `AssetMovements` row with the values before and after, so an asset always equals its latest movement (tested).
- Holders are `Staff` entries, not user accounts. Names from the import stay as text until a person confirms the match; **names are never linked automatically**.

### 3.1 Add to stock without assigning
- Allowed for the ITC group, IT Approvers, and custodians (own offices). The form has no holder field.
- One asset, or up to 200 of the same model, one line each; all are saved or none. Duplicate tag, serial number or IMEI is refused and the existing asset named.
- The asset is `In stock` at once and in the in-stock report; it is free to issue only if Working.
- The person who added it can correct or cancel it until its first movement, then only the IT Approver. Rows are never deleted.

### 3.2 In-stock report
Every asset with status In stock, whatever its source. Reserved assets are a separate total. An asset leaves the report when it is reserved, issued, sent, or cancelled. Excel and PDF.

## 4. Requests and approvals (`Data/AssetRequests.cs`)
Number: `NCS/AST/<office code|GEN>/<FY>/<serial>`. The office code is the one used in inward numbers.

| Kind | Steps |
|---|---|
| New asset | Recommending officer → custodian (stock check) → **from stock:** IT approval → issue → acknowledgement. **Not in stock:** IT proposal → Finance (if the rule says so) → sanction (one or two officers) → order and receipt → issue → acknowledgement |
| Replacement | As above, then waits until the old asset is received back |
| Transfer to an employee | Recommending officer → new holder acknowledges |
| Repair | IT: free repair, paid (Finance / sanction), or not repairable → repaired, to the holder or the store |
| Loss | Recommending officer → IT opinion → (Finance) → sanction → Lost |
| Disposal (up to 100 assets of one office) | Custodian → IT opinion → (Finance) → sanction → recorded with method, date and data-wipe confirmation |

**Rules enforced on the server**
- The raiser and the beneficiary cannot take a deciding step. One person cannot take two deciding steps in a round (from submission or resubmission).
- The person who sanctioned a purchase cannot receive the goods.
- An order above the sanctioned amount goes back for a fresh sanction. The order is not recorded.
- An asset can be on one open request only (unique index `UX_AssetRequestAssets_Active`), so a double reservation is impossible.
- Return, Reject and Cancel need remarks. Rejection, withdrawal and cancellation release reservations.
- A disputed issue goes back to the custodian; other units already handed over stay with the holder.
- **Absent officer:** the Administrator can reassign a recommendation or sanction, with a reason. An officer can name a delegate for up to 90 days. Both appear in the history.
- Approval rules are never edited: a rule is retired and a new one added. A request keeps the officers of the rule it was sent under.

## 5. Permissions (`AssetAccess`)
| Right | Given by | Can do |
|---|---|---|
| ITC group | Vertical | Add to stock, in-stock report (all offices), own new entries |
| Custodian (one office or all) | Administrator | Stock check, issue, receive, inspect, send, verify, propose disposal, consumables |
| IT Approver | Administrator | IT steps, corrections, holder matching, differences, exit sign-off |
| Asset Finance | Administrator | Budget step, ERP value import, read all |
| Asset Viewer | Administrator | Read all |
| Administrator | Role | Access, settings, import, matching, verification cycles, reassignment, read all. Never grants to themselves |
| Auditor | Role | Read all |
| Everyone | — | Own assets and requests; number of free assets per office |

Anything a user may not see answers 404. Holders and ITC members do not see earlier holders' names.

## 6. Import (`Data/AssetImport.cs`)
CSV in memory: preview, then all rows or none. Matched on the tag, or on the source reference when there is no tag. **A re-import never changes holder, office, status, condition or serial number**; differences are listed. A second CSV updates ERP values only. Site codes live in `AssetSites`, not in `MasterItems.Code` (inward numbers). The real list contains names and values and must never be put in the repository.

## 7. Daily job, verification and exit
- **Daily job** (`AssetScheduler`, after `ReminderHour`): exit tasks, lapsed reservations, one digest per officer, acknowledgement and return reminders, escalation to viewers and IT.
- **Physical verification:** a cycle covers all assets or only those To verify / Untraceable. Holders confirm their own; custodians the rest. Recording what was found also confirms the asset. It closes only when everything is verified and differences are settled.
- **Exit clearance** opens when "Active to" is set for someone who holds assets. Sign-off is refused while anything is still in their name.

## 8. Data: migration 9
New tables only: `Assets`, `AssetMovements`, `AssetTypes`, `AssetSites`, `AssetMembers` (+History), `AssetDelegations`, `AssetRules`, `AssetRequests`, `AssetRequestAssets`, `AssetRequestActions`, `AssetRequestFiles`, `AssetSerials`, `AssetState`, `AssetConsumables` (+Entries), `AssetVerifications` (+Items), `AssetExits`, `AssetImports`. Triggers keep movements, approval history, access history, consumable entries and imports append-only, and stop deletion of assets and files. Release 1.7.0 runs on the upgraded database and ignores them.

## 9. Settings (section `Assets`; all optional)
| Key | Default | Effect |
|---|---|---|
| `Enabled` | `true` | Shows or hides the module |
| `NumberPrefix` | `NCS/AST` | Start of request numbers |
| `ItcVerticalId` / `ItcVerticalName` | `0` / `ITC` | ITC group, if not chosen on Assets → Access |
| `ReservationDays` / `ReservationWarnDays` | `15` / `3` | Reservation from stock lapses / warning before |
| `AckReminderDays` / `EscalateDays` | `3` / `7` | Reminders |
| `ExpirySoonDays` | `60` | Warranty and AMC tile |
| `ReminderHour` | `9` | Hour of the daily job |
| `MaxImportRows` / `MaxImportKB` | `5000` / `1900` | CSV limits |

## 10. Tests
`AssetTests.cs` (rules, segregation, concurrency, import, verification, exit, page access by role, 20,000 assets / 100,000 movements) and `tests/e2e/assets.e2e.js`. Upgrade from a 1.7.0 database: row counts unchanged, migration applied once, `--verify-audit` passes, 1.7.0 starts on the upgraded database.

## 11. Known limits
- No e-mail (the portal has none); no QR code on labels.
- "Reassign" covers steps held by one officer. Steps held by a role are done by anyone with the role.
- A purchase links to its inward invoice by number; payment stays in Inward → Invoices.
