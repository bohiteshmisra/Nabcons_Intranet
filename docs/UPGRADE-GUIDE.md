# NABCONS Intranet — Upgrading an Existing Installation (keeps all data)

Use this every time a new version is released. **Your users, circulars, documents, requests, notices, audit log, backups and settings stay exactly as they are.** Only the program files are replaced.

## Why your data is safe

| What | Where it lives | During an upgrade |
|---|---|---|
| Users, roles, staff directory, circulars, requests, notices, audit log | `data\intranet.db` | **Never replaced.** If a new version needs extra fields, it *adds* them automatically on first start, after saving a safety copy of the database in `backups\` |
| Uploaded circulars and attachments | `documents\` | Never touched |
| Backups | `backups\` | Never touched; a fresh full backup is taken first |
| Your settings (port, branding, sign-in mode, backup time) | `appsettings.json` | **Kept.** The new version's default file is saved alongside as `appsettings.new-version.json` for reference only |
| Program (`NabconsIntranet.exe`, `wwwroot\`, `.bat` files, `docs\`) | application folder | Replaced; the old program is kept in `previous-version\` for roll-back |

Rules followed by every release:
- Database changes are **additive only**: new tables or columns, never deletions or renames.
- New settings always have safe built-in defaults, so your existing `appsettings.json` keeps working.
- The demo data is only ever loaded into an *empty* database, so it can never mix into live data.

## The release cycle

1. **You ask for a change.** The change is made on a separate GitHub branch, for example `claude/v1.0.2-<topic>`, never directly on `main`.
2. **You review it.** The branch contains the rebuilt package in `release\`. Try it on a spare PC or a copy (see "Trying a new version safely" below).
3. **You confirm.** Only then is the branch merged into `main`, the version that counts as approved.
4. **You upgrade the live intranet** with the steps below.

## Upgrade steps (about 5 minutes; do it outside office hours)

1. Download the new ZIP (for example `NABCONS-Intranet-v1.0.2-win-x64.zip`) from the `release` folder of the approved `main` branch. Transfer it to the office PC by the IT-approved method and check its SHA-256 (Deployment Guide section 2).
2. Extract it to a **new, temporary** folder, for example `C:\NABCONSIntranet\new-version\`. Do **not** extract it over the existing installation.
3. In that new folder, right-click **`Upgrade-Existing-Intranet.bat`** → **Run as administrator**.
4. When asked, type the folder of the existing intranet, or press Enter for `C:\NABCONSIntranet\NABCONS-Intranet`.
5. The script then:
   1. stops the intranet (the Windows service, or asks you to close the black window);
   2. takes a **full backup** with the current program (it stops if the backup fails, and nothing is changed);
   3. saves the current program to `previous-version\`;
   4. copies in the new program files, skipping `data`, `documents`, `backups`, `logs` and `appsettings.json`;
   5. restarts the service, or tells you to run `Start-Intranet.bat`.
6. Open the intranet and check:
   - **Administration → System information** shows the new version;
   - a few known users can sign in, a known circular opens and downloads;
   - **Audit → Verify integrity** passes.
7. Delete the temporary `new-version` folder.

If the new version changed the database, the black window and *Audit log* show "Database upgraded to schema version N", and the safety copy is in `backups\pre-upgrade-schema…db`.

## Running the database upgrade by hand (optional)

With the intranet stopped, open a Command Prompt in the application folder and run `NabconsIntranet.exe --migrate`. It takes a full backup, then applies any database changes, and prints what it did. It is safe to run more than once. Without this step, the same upgrade runs automatically on the next start.

## If something is wrong: roll back

1. In the installed folder, right-click **`Rollback-Upgrade.bat`** → *Run as administrator*. It puts back the previous program from `previous-version\`. Your data is untouched and still works with the previous program.
2. Only if the *data itself* looks wrong (very unlikely): stop the intranet, run `Restore-Backup.bat` and choose the backup ZIP created at the start of the upgrade (the newest ZIP in `backups\` from that date).

## Trying a new version safely before upgrading (recommended)

On a spare PC, or in a different folder on the same PC while the live intranet is stopped:

1. Copy the whole live application folder, or restore last night's backup ZIP into a copy (`Restore-Backup.bat`).
2. In that copy, change `"Urls"` in `appsettings.json` to another port (e.g. `http://0.0.0.0:8090`) so it cannot clash with the live intranet.
3. Run `Upgrade-Existing-Intranet.bat` from the new version, pointing it at the **copy**.
4. Test with your real data. When satisfied, confirm the merge and upgrade the live installation.

## Upgrading to 1.8.1 (from 1.8.0)
- **Database:** no change (schema 9).
- A vertical named *Information Technology Group* is now recognised as ITC without a setting. A vertical already chosen on *Assets → Access* is kept.

## Upgrading to 1.8.0 (Asset management)
- **Database:** schema 8 → 9. Only new tables are added; nothing in existing tables changes.
- **After the upgrade** the Assets tab is empty. Follow steps 3 to 5 of `SETUP_GUIDE.md` (access, site codes, approval rules, import).
- **Until access is given**, nobody can add or issue assets; until approval rules exist, purchases, paid repairs, losses and disposals cannot be sanctioned.
- **Roll-back:** 1.7.0 runs on the upgraded database and ignores the asset tables; the data reappears when 1.8.0 is reinstalled.

## Upgrading to 1.7.0 (Inward register and invoices)
- The database goes from schema 7 to **8**: new inward and invoice tables, one new column on e-Notes (`SourceInwardId`, empty for existing notes) and eight inward categories in the master lists. Nothing existing changes; the upgrade takes a backup first.
- No demo data is added to your database.
- After the upgrade: set office codes (*Master lists → Offices / Locations*) and grant Inward access (*Inward → Access*), see the Deployment Guide.
- **Roll-back:** 1.6.0 runs on the upgraded database and ignores the inward tables; inward data and grants reappear when 1.7.0 is reinstalled.

## Upgrading to 1.6.0 (Compliance Management)
- The database goes from schema 6 to **7** (new compliance tables only; nothing existing changes). The upgrade takes a backup first, as always.
- After the upgrade nobody sees Compliance until the first Compliance Admin is created with `Grant-Compliance-Admin.bat` (see the Deployment Guide, section 5).
- **Roll-back:** 1.5.0 runs on the upgraded database and ignores the compliance tables; compliance data and access grants are kept and reappear when 1.6.0 is reinstalled.
- Each upgrade leaves a `pre-upgrade-*.db` copy next to the database; delete old copies once the new version has run well for a week.

## Upgrading from 1.0.0 (the first release)

Version 1.0.0 did not include the upgrade script, but that doesn't matter: you always run the script from the **new** version's folder. Follow the steps above as written.
