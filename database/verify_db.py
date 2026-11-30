import os
import sqlite3

DB_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "dormfix.db")

if not os.path.exists(DB_PATH):
    print(f"Local SQLite database not found at {DB_PATH} (expected on clean clones; *.db files are gitignored).")
    raise SystemExit(0)

conn = sqlite3.connect(DB_PATH)
cur = conn.cursor()

print("=" * 60)
print("DORMFIX LOCAL DATABASE INTEGRITY CHECK (NO PII OUTPUT)")
print("=" * 60)

print("\n1. Table record counts:")
for (t_name,) in cur.execute(
    "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;"
).fetchall():
    count = cur.execute(f'SELECT COUNT(*) FROM "{t_name}"').fetchone()[0]
    print(f"  - {t_name:28}: {count:5} records")

print("\n2. Buildings summary:")
for row in cur.execute(
    'SELECT "Code", "Name", "TotalRooms", "Capacity" FROM buildings ORDER BY "Id";'
).fetchall():
    print(f"  {row[0]:4} | {row[1]:35} | Phòng: {row[2]:2} | Sức chứa: {row[3]}")

conn.close()
