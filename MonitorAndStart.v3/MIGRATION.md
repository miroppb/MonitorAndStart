# Migrating MonitorAndStart v2 to v3

## 1. Create the v3 database

```sql
CREATE DATABASE IF NOT EXISTS monitorandstart_v3 CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
```

Run the v3 schema:

```powershell
mysql -u root -p monitorandstart_v3 < MonitorAndStart.v3.Core/Sql/schema.sql
```

## 2. Migrate with the CLI

```powershell
$env:MAS_V2_DB = "Server=localhost;Database=monitorandstart;Uid=root;Pwd=yourpassword;"
$env:MAS_V3_DB = "Server=localhost;Database=monitorandstart_v3;Uid=root;Pwd=yourpassword;"
dotnet run --project MonitorAndStart.v3.Runner -- --migrate
```

The migrator copies:
- jobs rows verbatim (same type/payload contract)
- workflows as branched graphs:
  - each v2 linear job becomes a node
  - successful completion advances to the next job
  - failure stops unless `NextOnFailure` is later edited
  - interval schedule is derived from v2 interval minutes

## 3. Run the v3 UI

```powershell
$env:MAS_DB = "Server=localhost;Database=monitorandstart_v3;Uid=root;Pwd=yourpassword;"
dotnet run --project MonitorAndStart.v3
```

## Existing v3 database upgrade

If you already ran an earlier v3 schema, add the persisted scheduling and per-PC web columns before running the upgraded app:

```sql
ALTER TABLE workflows ADD COLUMN lastrun datetime NULL;
ALTER TABLE workflows ADD COLUMN nexttimetorun datetime NULL;
ALTER TABLE settings ADD COLUMN webusername TEXT NULL;
ALTER TABLE settings ADD COLUMN webpassword TEXT NULL;
```

## Notes

- Run v2 and v3 against different databases.
- Job payloads (`jobs.json`) remain compatible.
- Branch edges (`NextOnFailure`, `NextOnSkipped`, etc.) can be edited visually in the Workflow Editor.
- The HTTP control surface now starts only when `settings.runserver = true`.