# MonitorAndStart

MonitorAndStart is a custom Windows task scheduler built with WPF and .NET 8. It lets you define, schedule, and manage jobs and node-graph workflows: each step can branch on success, failure or skip, with retries and per-PC scheduling. Jobs can run scripts, files, services, API calls and more. Data lives in MySQL and is accessed with Dapper.

Version 3 (v3) is the current line. The original MVVM UI is kept under `MonitorAndStart.v2/` as legacy; see [MIGRATION.md](MonitorAndStart.v3/MIGRATION.md) to move an existing v2 database to v3.

## Features

- **Graph workflows:** Nodes can branch on success, failure or skip; the engine detects cycles, guards against concurrent runs and supports retries.
- **Scheduling:** Interval schedules (minutes, hours, days, weeks) with persisted `lastrun` / `nexttimetorun` and optional run-on-start.
- **Job types:** Files, scripts, services, stuck-file checks, API calls and pauses.
- **MySQL storage:** Jobs, workflows, settings and per-run/per-step history in MySQL, accessed with Dapper.
- **WPF UI:** Editors for jobs, workflows and settings, including a visual workflow editor.
- **Web control:** Optional localhost HTTP endpoint with a small UI and API for viewing and triggering workflows.
- **Non-admin execution:** `NonAdminLauncher` runs executables with streamed output and kill control.
- **Update support:** Checks a remote XML feed for updates.

## Requirements

- .NET 8 SDK
- MySQL Server (tested with MariaDB)
- Visual Studio 2022 (recommended)
- NuGet packages are restored automatically from the project files (Dapper, MySqlConnector, Serilog, AutoUpdater.NET, ...)

## Getting Started (v3)

1. **Clone the repository:** `git clone https://github.com/miroppb/MonitorAndStart.git`

2. **Create the database:**
   - Create a database, for example `monitorandstart_v3`.
   - Apply `MonitorAndStart.v3.Core/Sql/schema.sql` (the same schema is reproduced below).

3. **Configure the connection:**
   - Edit `ConnectionStrings:Default` in `MonitorAndStart.v3/appsettings.json`, or set the `MAS_DB` environment variable to override it at runtime.
   - `Updates:Url` in the same file points at the update feed.

4. **Build and run:**
   - Open `MonitorAndStart.sln` in Visual Studio 2022, or run `dotnet run --project MonitorAndStart.v3`.

5. **Optional tooling:**
   - `dotnet run --project MonitorAndStart.v3.Runner -- --smoke` runs a self-contained engine check.
   - `dotnet run --project MonitorAndStart.v3.Runner` runs all enabled workflows for the current machine.

### Migrating from v2

Run v2 and v3 against separate databases. The full procedure is in [MIGRATION.md](MonitorAndStart.v3/MIGRATION.md); in short:

```powershell
$env:MAS_V2_DB = "Server=localhost;Database=monitorandstart;Uid=...;Pwd=...;"
$env:MAS_V3_DB = "Server=localhost;Database=monitorandstart_v3;Uid=...;Pwd=...;"
dotnet run --project MonitorAndStart.v3.Runner -- --migrate
```

Job payloads remain compatible and linear v2 workflows become branched v3 graphs. `migrate_v3_to_v3.5.py` converts older v3 workflows that still reference jobs by id into inline job nodes.

### Web control endpoint

Set `settings.runserver = 1` (and optionally `serverport`, default `5000`) in the v3 database to start the web host with the WPF app. It binds to `http://localhost:<port>`, uses `webusername` / `webpassword` for the UI, and exposes `/health`, `/api/workflows`, `POST /api/workflows/{id}/run`, node/job enable-disable endpoints and `/api/logs`.

## MySQL Table Schema (v3)

Canonical source: `MonitorAndStart.v3.Core/Sql/schema.sql`. The v2 UI used a different `workflows` layout (flat `jobIDs`, `selectedinterval`, `intervalinminutes`); see [MIGRATION.md](MonitorAndStart.v3/MIGRATION.md) for the v2 → v3 conversion.

```
CREATE TABLE IF NOT EXISTS `jobs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `enabled` int(1) NOT NULL DEFAULT 1,
  `pcname` text DEFAULT NULL,
  `type` int(5) NOT NULL DEFAULT 0,
  `name` text DEFAULT NULL,
  `json` longtext DEFAULT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `workflows` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `pcname` text DEFAULT NULL,
  `name` text DEFAULT NULL,
  `enabled` int(1) NOT NULL DEFAULT 1,
  `runonstart` int(1) DEFAULT 0,
  `notify` int(1) DEFAULT 0,
  `lastrun` datetime DEFAULT NULL,
  `nexttimetorun` datetime DEFAULT NULL,
  `graphjson` longtext DEFAULT NULL,
  `schedulejson` longtext DEFAULT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE `settings` (
  `id` INT(11) NOT NULL AUTO_INCREMENT,
  `pcname` TEXT NOT NULL,
  `notificationengine` TEXT,
  `apichannel` TEXT,
  `console` INT(11) NULL DEFAULT NULL,
  `runserver` TINYINT(1) NULL DEFAULT NULL,
  `serverport` SMALLINT(6) NULL DEFAULT NULL,
  `webusername` TEXT NULL,
  `webpassword` TEXT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `logs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `pcname` tinytext NOT NULL,
  `datetime` datetime NOT NULL,
  `log` text NOT NULL,
  PRIMARY KEY (`id`) USING BTREE
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE `workflow_runs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `workflow_id` int(11) NOT NULL,
  `pcname` text,
  `started_utc` datetime NOT NULL,
  `ended_utc` datetime NOT NULL,
  `success` tinyint(1) NOT NULL,
  `failure_reason` text,
  PRIMARY KEY (`id`),
  KEY `idx_workflow_runs_workflow` (`workflow_id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE `step_runs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `run_id` int(11) NOT NULL,
  `node_id` varchar(64) NOT NULL,
  `job_id` int(11) NULL,
  `outcome` int(5) NOT NULL,
  `attempts` int(5) NOT NULL,
  `duration_ms` bigint NOT NULL,
  `error` text,
  `started_utc` datetime NOT NULL,
  PRIMARY KEY (`id`),
  KEY `idx_step_runs_run` (`run_id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;
```

## Project Structure

- `MonitorAndStart.v3/` — Current WPF UI: `MainWindow`, `JobEditorWindow`, `WorkflowEditorWindow`, `SettingsWindow`, `StartupPreferencesStore`, and `Web/WebServerHost.cs` (the embedded HTTP host).
- `MonitorAndStart.v3.Core/` — UI-free library: MySQL repositories, `WorkflowEngine` (node-graph execution, branching, retries, cycle detection, concurrency guards), `JobSerializer`, job classes (`FileJob`, `ScriptJob`, `ServiceJob`, `StuckJob`, `ApiJob`, `PauseJob`), `WorkflowSchedulerHost`, notifications and `Sql/schema.sql`.
- `MonitorAndStart.v3.Runner/` — Console host that runs workflows from MySQL; `--smoke` for an engine check, `--migrate` for the v2 → v3 conversion.
- `NonAdminLauncher/` — Windows named-pipe server that lets the UI launch executables with stdout/stderr streaming and kill control.
- `MonitorAndStart.v3/MIGRATION.md` — Step-by-step v2 → v3 database migration guide.
- `migrate_v3_to_v3.5.py` — Converts older v3 workflows that reference jobs by id into inline job nodes.
- `MonitorAndStart.v2/` — Legacy MVVM WPF UI (.NET 8, superseded by v3): models, view models and its own `WebServerHost`.

## Security

The web UI requires Basic auth using the per-PC `webusername` / `webpassword` values in `settings`. The `/api/...` and `/health` endpoints are currently unauthenticated and the host binds to `localhost` only — do not expose the port to the network. Keep database credentials out of source control; `MAS_DB` can supply them at runtime instead.

## License

This project is licensed under the MIT License — see [choosealicense.com/licenses/mit](https://choosealicense.com/licenses/mit/).