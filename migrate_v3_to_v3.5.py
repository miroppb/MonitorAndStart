#!/usr/bin/env python3
"""Migrate MonitorAndStart v3 database (reusable jobs) to v3.5 (inline job nodes).

Usage:
    python migrate_v3_to_v3.5.py --host localhost --user root --password secret --database monitorandstart_v3

Requires: pip install pymysql
"""
import argparse, json, pymysql

JOB_TYPE_MAP = {0: 0, 1: 1, 2: 2, 3: 3, 4: 4, 5: 5}  # identity; types unchanged

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="localhost")
    ap.add_argument("--port", type=int, default=3306)
    ap.add_argument("--user", default="root")
    ap.add_argument("--password", default="")
    ap.add_argument("--database", required=True)
    args = ap.parse_args()

    conn = pymysql.connect(host=args.host, port=args.port, user=args.user,
                           password=args.password, database=args.database,
                           charset="utf8mb4", cursorclass=pymysql.cursors.DictCursor)
    cur = conn.cursor()

    # Load jobs
    cur.execute("SELECT id, enabled, pcname, type, name, json FROM jobs")
    jobs = {r["id"]: r for r in cur.fetchall()}

    # Migrate workflows
    cur.execute("SELECT id, graphjson FROM workflows")
    rows = cur.fetchall()
    for row in rows:
        wf_id = row["id"]
        gj = row["graphjson"]
        if not gj:
            continue
        try:
            doc = json.loads(gj)
        except Exception:
            print(f"workflow {wf_id}: bad graphjson, skip")
            continue
        nodes = doc.get("Nodes") or doc.get("nodes") or []
        changed = False
        for node in nodes:
            job_id = node.get("JobId") or node.get("jobId")
            if job_id is None:
                continue
            job = jobs.get(job_id)
            if job is None:
                print(f"workflow {wf_id}: node references missing job {job_id}")
                node["JobId"] = None
                continue
            # Build inline payload from job's json (already type-specific)
            node["JobType"] = job["type"]
            node["Name"] = node.get("Name") or job["name"]
            node["IsJobEnabled"] = bool(job["enabled"])
            node["JobJson"] = job["json"]
            node["JobId"] = None
            changed = True
        if changed:
            new_gj = json.dumps(doc, separators=(",", ":"))
            cur.execute("UPDATE workflows SET graphjson=%s WHERE id=%s", (new_gj, wf_id))
            print(f"workflow {wf_id}: migrated")
    conn.commit()
    print("Done. (jobs table left in place; safe to drop manually.)")
    cur.close()
    conn.close()

if __name__ == "__main__":
    main()
