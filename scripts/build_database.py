#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
DormFix Database Builder from 'DS TẠM TRÚ.xlsx'
- Extracts Buildings (A1 - A11)
- Extracts Rooms with Capacities and Amenities (Điều hòa, Nóng lạnh)
- Extracts Students with:
    + student_code (Mã SV)
    + full_name (Họ tên)
    + email (mã sinh viên + @ms.ictu.edu.vn)
    + phone, gender, date_of_birth, cccd, hometown, ethnicity
    + parent_name, parent_phone
    + room assignment
- Seeds Admin/Warden accounts, Equipment Categories, Triage Keywords
- Outputs:
    1. database/dormfix.db (SQLite database)
    2. database/schema_sqlserver.sql (MS SQL Server script)
    3. database/schema_postgresql.sql (PostgreSQL script)
    4. src/DormFix.Infrastructure/Data/Seed/residency-topology.json (Topology JSON)
"""

import os
import sys
import re
import json
import sqlite3
import zipfile
import hashlib
import base64
import xml.etree.ElementTree as ET
from datetime import datetime, timedelta
from collections import defaultdict

PROJECT_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXCEL_PATH = os.path.join(PROJECT_ROOT, "DS TẠM TRÚ.xlsx")
DATABASE_DIR = os.path.join(PROJECT_ROOT, "database")
SQLITE_PATH = os.path.join(DATABASE_DIR, "dormfix.db")
SQLSERVER_PATH = os.path.join(DATABASE_DIR, "schema_sqlserver.sql")
POSTGRES_PATH = os.path.join(DATABASE_DIR, "schema_postgresql.sql")
TOPOLOGY_DIR = os.path.join(PROJECT_ROOT, "src", "DormFix.Infrastructure", "Data", "Seed")
TOPOLOGY_PATH = os.path.join(TOPOLOGY_DIR, "residency-topology.json")


def generate_pbkdf2_hash(password: str) -> str:
    """Generate PBKDF2 hash compatible with DormFix PasswordHasher."""
    salt = os.urandom(16)
    key = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, 100000, 32)
    salt_b64 = base64.b64encode(salt).decode("utf-8")
    key_b64 = base64.b64encode(key).decode("utf-8")
    return f"{salt_b64}:100000:{key_b64}"


def parse_dob(val: str) -> str | None:
    if not val:
        return None
    val = str(val).strip().replace("//", "/").replace(" ", "")
    if val == "29/102007":
        val = "29/10/2007"
    try:
        f = float(val)
        if 10000 <= f <= 60000:
            dt = datetime(1899, 12, 30) + timedelta(days=f)
            return dt.strftime("%Y-%m-%d")
    except (ValueError, OverflowError):
        pass
    for fmt in ("%d/%m/%Y", "%d-%m-%Y", "%d/%m/%y", "%Y-%m-%d"):
        try:
            dt = datetime.strptime(val, fmt)
            if 1950 <= dt.year <= 2025:
                return dt.strftime("%Y-%m-%d")
        except ValueError:
            pass
    parts = re.split(r"[/.-]", val)
    if len(parts) == 3:
        try:
            d_str, m_str, y_str = parts[0], parts[1], parts[2]
            if len(d_str) > 2 and len(y_str) <= 2:
                d_str, y_str = y_str, d_str
            if len(y_str) == 5 and y_str.startswith("200"):
                y_str = "200" + y_str[-1]
            y = int(y_str)
            if y == 1006:
                y = 2006
            if y in (228, 28):
                y = 2008
            if y < 100:
                y += 2000 if y < 50 else 1900
            m = int(m_str)
            if len(d_str) == 3 and int(d_str) > 31:
                d_str = d_str[:2]
            d = int(d_str)
            dt = datetime(y, m, d)
            if 1950 <= dt.year <= 2025:
                return dt.strftime("%Y-%m-%d")
        except Exception:
            pass
    return None


def parse_room_cell(raw: str):
    """
    Parse room raw string e.g. 'P166\\nĐHNL\\n5/5'
    Returns (room_name, capacity, amenities)
    """
    if not raw:
        return ("P_UNASSIGNED", 4, "Tiêu chuẩn")
    lines = [line.strip() for line in raw.split("\n") if line.strip()]
    cap_match = re.search(r"(\d+)\s*/\s*(\d+)", raw)
    capacity = int(cap_match.group(2)) if cap_match else 4

    amenities_list = []
    if "ĐHNL" in raw or ("ĐH" in raw and "NL" in raw):
        amenities_list.append("Điều hòa & Nóng lạnh")
    elif "ĐH" in raw:
        amenities_list.append("Điều hòa")
    elif "NL" in raw:
        amenities_list.append("Nóng lạnh")
    amenities = ", ".join(amenities_list) if amenities_list else "Tiêu chuẩn"

    first_line = lines[0].strip()
    if re.match(r"^TH\s+TO\b", first_line, re.IGNORECASE):
        room_name = "TH TO"
    elif re.match(r"^TH\s+B[EÉ]\b", first_line, re.IGNORECASE):
        room_name = "TH BE"
    else:
        room_match = re.search(
            r"^(P\s*\d+[a-zA-Z]?|TH\d*(?:\s*A\d+)?|P\.[0-9]+|\d+)", first_line, re.IGNORECASE
        )
        if room_match:
            room_name = room_match.group(0).replace(" ", "").upper()
        else:
            room_name = first_line.replace(" ", "").upper()

    return (room_name, capacity, amenities)


def load_excel_data():
    if not os.path.exists(EXCEL_PATH):
        raise FileNotFoundError(f"File not found: {EXCEL_PATH}")

    print(f"Reading workbook: {EXCEL_PATH}...")
    with zipfile.ZipFile(EXCEL_PATH, "r") as z:
        shared_strings = []
        if "xl/sharedStrings.xml" in z.namelist():
            sstree = ET.fromstring(z.read("xl/sharedStrings.xml"))
            ns = {"s": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
            for si in sstree.findall("s:si", ns):
                t = si.find("s:t", ns)
                if t is not None and t.text:
                    shared_strings.append(t.text)
                else:
                    txt = "".join(
                        [elem.text for elem in si.findall(".//s:t", ns) if elem.text]
                    )
                    shared_strings.append(txt)

        # Main sheet is sheet11.xml ("DANH SÁCH TỔNG")
        st = ET.fromstring(z.read("xl/worksheets/sheet11.xml"))
        ns = {"s": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
        rows = st.findall(".//s:row", ns)

        curr_b = ""
        curr_room_raw = ""
        curr_room_name = ""
        curr_cap = 4
        curr_amenities = "Tiêu chuẩn"

        # buildings: dict of b_code -> { "code": b_code, "name": ..., "rooms": { room_name: {"capacity": ..., "amenities": ...} } }
        buildings_dict = {}
        students = []

        seen_mssv = {}

        for r_idx, r in enumerate(rows[2:], start=3):
            row_dict = {}
            for c in r.findall("s:c", ns):
                col_letter = re.sub(r"[0-9]", "", c.attrib.get("r", ""))
                v = c.find("s:v", ns)
                val = v.text if v is not None else ""
                if c.attrib.get("t") == "s" and val.isdigit():
                    val = (
                        shared_strings[int(val)]
                        if int(val) < len(shared_strings)
                        else val
                    )
                row_dict[col_letter] = val.strip()

            b_code = row_dict.get("B", "").strip().upper()
            if b_code:
                curr_b = b_code
                if curr_b not in buildings_dict:
                    buildings_dict[curr_b] = {
                        "code": curr_b,
                        "name": f"Tòa {curr_b}",
                        "rooms": {},
                    }

            c_room = row_dict.get("C", "").strip()
            if c_room:
                curr_room_raw = c_room
                curr_room_name, curr_cap, curr_amenities = parse_room_cell(
                    curr_room_raw
                )

            name = row_dict.get("D", "").strip()
            if not name:
                continue

            if not curr_room_name:
                curr_room_name = "P1"
                curr_cap = 4
                curr_amenities = "Tiêu chuẩn"

            # Register room in building
            if curr_b not in buildings_dict:
                buildings_dict[curr_b] = {
                    "code": curr_b,
                    "name": f"Tòa {curr_b}",
                    "rooms": {},
                }

            if curr_room_name not in buildings_dict[curr_b]["rooms"]:
                buildings_dict[curr_b]["rooms"][curr_room_name] = {
                    "capacity": curr_cap,
                    "amenities": curr_amenities,
                }
            else:
                # Update max capacity
                buildings_dict[curr_b]["rooms"][curr_room_name]["capacity"] = max(
                    buildings_dict[curr_b]["rooms"][curr_room_name]["capacity"],
                    curr_cap,
                )

            mssv_raw = row_dict.get("K", "").strip()
            cccd = row_dict.get("H", "").strip()
            gender = 1 if row_dict.get("F") else (2 if row_dict.get("G") else 1)
            dob = parse_dob(row_dict.get("E", ""))
            phone = re.sub(r"[^0-9]", "", row_dict.get("L", ""))

            # Handle duplicate or empty MSSV
            student_code = mssv_raw
            if not student_code or student_code == "DTC":
                if cccd:
                    student_code = f"DTC{cccd[-9:]}"
                else:
                    student_code = f"DTC{r_idx:06d}"

            # Check if this student code already appeared
            if student_code in seen_mssv:
                prev_student = seen_mssv[student_code]
                if prev_student["full_name"] == name:
                    # Same person transferred or listed twice: make student_code unique for previous or update
                    # To satisfy unique constraint while preserving records:
                    student_code = f"{student_code}_K{r_idx}"
                else:
                    # Typo in MSSV for different student (e.g. Lý Quốc Vinh)
                    if cccd:
                        student_code = f"DTC{cccd[-9:]}"
                    else:
                        student_code = f"{student_code}_{r_idx}"

            # Email according to user requirement: student_code + "@ms.ictu.edu.vn"
            # Canonical standard: lowercased for uniform login and email routing
            email = f"{student_code.lower()}@ms.ictu.edu.vn"

            student_record = {
                "row_num": r_idx,
                "building_code": curr_b,
                "room_number": curr_room_name,
                "student_code": student_code,
                "full_name": name,
                "email": email,
                "gender": gender,
                "dob": dob,
                "phone": phone,
                "cccd": cccd,
                "hometown": row_dict.get("I", "").strip(),
                "ethnicity": row_dict.get("J", "").strip(),
                "parent_name": row_dict.get("M", "").strip(),
                "parent_phone": re.sub(r"[^0-9]", "", row_dict.get("N", "")),
            }
            students.append(student_record)
            seen_mssv[student_code] = student_record

        print(
            f"Extracted {len(buildings_dict)} buildings and {len(students)} students."
        )
        return buildings_dict, students


def main():
    os.makedirs(DATABASE_DIR, exist_ok=True)
    os.makedirs(TOPOLOGY_DIR, exist_ok=True)

    buildings_dict, students = load_excel_data()

    # Sort buildings A1 to A11
    def building_sort_key(b):
        num_part = re.sub(r"[^0-9]", "", b)
        return int(num_part) if num_part else 999

    sorted_b_codes = sorted(buildings_dict.keys(), key=building_sort_key)

    # Building area and designated gender
    # A1-A6: Khu Bắc / Khu Nam, A10/A11: Nam, A2: Nữ, etc.
    building_metadata = {
        "A1": {
            "name": "Tòa A1 (Ký túc xá Nam - Nữ)",
            "area": 1,
            "gender": 1,
        },  # 1=Nam, 2=Nu
        "A2": {"name": "Tòa A2 (Ký túc xá Nữ)", "area": 1, "gender": 2},
        "A3": {"name": "Tòa A3 (Ký túc xá Nữ)", "area": 1, "gender": 2},
        "A4": {"name": "Tòa A4 (Ký túc xá Nam - Nữ)", "area": 1, "gender": 1},
        "A5": {"name": "Tòa A5 (Ký túc xá Nam - Nữ)", "area": 1, "gender": 1},
        "A6": {"name": "Tòa A6 (Ký túc xá Nam - Nữ)", "area": 1, "gender": 1},
        "A7": {"name": "Tòa A7 (Ký túc xá Nam - Nữ)", "area": 2, "gender": 1},
        "A8": {"name": "Tòa A8 (Ký túc xá Nam)", "area": 2, "gender": 1},
        "A9": {"name": "Tòa A9 (Ký túc xá Nam)", "area": 2, "gender": 1},
        "A10": {"name": "Tòa A10 (Ký túc xá Nam)", "area": 2, "gender": 1},
        "A11": {"name": "Tòa A11 (Ký túc xá Nam)", "area": 2, "gender": 1},
    }

    # Structure data for DB
    buildings_list = []
    rooms_list = []
    room_lookup = {}  # (b_code, room_number) -> room_id

    b_id = 1
    r_id = 1

    for b_code in sorted_b_codes:
        meta = building_metadata.get(
            b_code, {"name": f"Tòa {b_code}", "area": 1, "gender": 1}
        )
        b_rooms = buildings_dict[b_code]["rooms"]

        # Sort rooms by number
        def room_sort_key(r_num):
            m = re.search(r"\d+", r_num)
            return int(m.group(0)) if m else 9999

        sorted_room_nums = sorted(b_rooms.keys(), key=room_sort_key)
        total_rooms = len(sorted_room_nums)
        total_cap = sum(b_rooms[r]["capacity"] for r in sorted_room_nums)

        buildings_list.append(
            {
                "id": b_id,
                "code": b_code,
                "name": meta["name"],
                "area": meta["area"],
                "designated_gender": meta["gender"],
                "total_rooms": total_rooms,
                "capacity": total_cap,
            }
        )

        th_rooms = [r for r in sorted_room_nums if "TH" in r.upper()]
        numbered_rooms = [r for r in sorted_room_nums if "TH" not in r.upper()]

        # Process TH (Tầng hầm - Basement: Floor = 0)
        for r_num in th_rooms:
            cap = b_rooms[r_num]["capacity"]
            raw_amenities = b_rooms[r_num]["amenities"]
            if raw_amenities == "Tiêu chuẩn":
                amenities = "Tầng hầm"
            else:
                amenities = f"Tầng hầm, {raw_amenities}"

            rooms_list.append(
                {
                    "id": r_id,
                    "building_id": b_id,
                    "building_code": b_code,
                    "room_number": r_num,
                    "floor": 0,  # TH là Tầng hầm (Basement = Floor 0)
                    "capacity": cap,
                    "amenities": amenities,
                    "qr_token": f"QR-{b_code}-{r_num.replace(' ', '-')}",
                }
            )
            room_lookup[(b_code, r_num)] = r_id
            r_id += 1

        # Process standard numbered rooms: 6 rooms per floor (floor 1, 2, 3)
        for idx, r_num in enumerate(numbered_rooms):
            floor = (idx // 6) + 1
            if floor > 4:
                floor = 4
            cap = b_rooms[r_num]["capacity"]
            amenities = b_rooms[r_num]["amenities"]

            rooms_list.append(
                {
                    "id": r_id,
                    "building_id": b_id,
                    "building_code": b_code,
                    "room_number": r_num,
                    "floor": floor,
                    "capacity": cap,
                    "amenities": amenities,
                    "qr_token": f"QR-{b_code}-{r_num.replace(' ', '-')}",
                }
            )
            room_lookup[(b_code, r_num)] = r_id
            r_id += 1

        b_id += 1

    # Map student to room_id and count occupancy
    room_occupancy = defaultdict(int)
    for s in students:
        rid = room_lookup.get((s["building_code"], s["room_number"]))
        s["room_id"] = rid
        if rid:
            room_occupancy[rid] += 1

    for r in rooms_list:
        r["current_occupancy"] = room_occupancy[r["id"]]

    default_password = os.environ.get("DORMFIX_SEED_PASSWORD")
    if not default_password:
        raise RuntimeError(
            "Set the DORMFIX_SEED_PASSWORD environment variable before generating local account records."
        )
    default_pw_hash = generate_pbkdf2_hash(default_password)

    # Categories & Keywords
    categories = [
        {"id": 1, "name": "Điện", "default_priority": 2, "is_active": True},
        {"id": 2, "name": "Nước", "default_priority": 2, "is_active": True},
        {"id": 3, "name": "Nội thất", "default_priority": 3, "is_active": True},
        {"id": 4, "name": "Mạng/Wifi", "default_priority": 3, "is_active": True},
        {"id": 5, "name": "Hạ tầng", "default_priority": 3, "is_active": True},
        {"id": 6, "name": "Khác", "default_priority": 3, "is_active": True},
    ]

    triage_keywords = [
        # Critical = 1
        ("chập điện", 1, False),
        ("cháy", 1, False),
        ("rò điện", 1, False),
        ("bốc khói", 1, False),
        ("nổ", 1, False),
        ("sập trần", 1, False),
        ("giật điện", 1, False),
        ("kẹt thang máy", 1, False),
        # Negative match (Normal = 3)
        ("cháy bóng đèn", 3, True),
        ("cháy cầu chì nhỏ", 3, True),
        # High = 2
        ("mất nước", 2, False),
        ("ngập", 2, False),
        ("vỡ ống", 2, False),
        ("rò rỉ", 2, False),
        ("mất điện", 2, False),
        ("hỏng khóa", 2, False),
        ("không khóa được", 2, False),
    ]

    # Optional local staff seed loaded from environment (never hardcoded in VCS)
    staff_json_raw = os.environ.get("DORMFIX_STAFF_SEED_JSON", "").strip()
    staff_users = json.loads(staff_json_raw) if staff_json_raw else []

    # 1. BUILD SQLITE DATABASE (dormfix.db)
    print(f"Building SQLite database: {SQLITE_PATH}...")
    if os.path.exists(SQLITE_PATH):
        os.remove(SQLITE_PATH)

    conn = sqlite3.connect(SQLITE_PATH)
    cur = conn.cursor()

    cur.executescript("""
    PRAGMA foreign_keys = OFF;

    CREATE TABLE buildings (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        Code TEXT NOT NULL UNIQUE,
        Name TEXT NOT NULL,
        Area INTEGER NOT NULL DEFAULT 1,
        DesignatedGender INTEGER NOT NULL DEFAULT 1,
        TotalRooms INTEGER NOT NULL DEFAULT 0,
        Capacity INTEGER NOT NULL DEFAULT 0
    );

    CREATE TABLE rooms (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        BuildingId INTEGER NOT NULL REFERENCES buildings(Id),
        RoomNumber TEXT NOT NULL,
        Floor INTEGER NOT NULL DEFAULT 1,
        CurrentOccupancy INTEGER NOT NULL DEFAULT 0,
        QrToken TEXT,
        Capacity INTEGER NOT NULL DEFAULT 4,
        ConfiguredStatus INTEGER,
        Amenities TEXT,
        UNIQUE(BuildingId, RoomNumber)
    );

    CREATE TABLE users (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        StudentCode TEXT NOT NULL UNIQUE,
        FullName TEXT NOT NULL,
        PasswordHash TEXT NOT NULL,
        Role INTEGER NOT NULL DEFAULT 1,
        Status INTEGER NOT NULL DEFAULT 1,
        MustChangePassword INTEGER NOT NULL DEFAULT 1,
        SecurityStamp TEXT NOT NULL,
        Gender INTEGER,
        DateOfBirth TEXT,
        RoomId INTEGER REFERENCES rooms(Id) ON DELETE SET NULL,
        Phone TEXT,
        Email TEXT NOT NULL,
        Nationality TEXT DEFAULT 'Việt Nam',
        Cccd TEXT,
        Hometown TEXT,
        Ethnicity TEXT,
        ParentName TEXT,
        ParentPhone TEXT,
        CreatedAt TEXT DEFAULT (datetime('now'))
    );

    CREATE TABLE room_assignments (
        Id TEXT PRIMARY KEY,
        StudentMssv TEXT NOT NULL REFERENCES users(StudentCode),
        RoomId INTEGER NOT NULL REFERENCES rooms(Id),
        StartDate TEXT NOT NULL DEFAULT '2026-09-01',
        EndDate TEXT,
        Status INTEGER NOT NULL DEFAULT 1,
        CheckoutInspectionNote TEXT
    );

    CREATE TABLE equipment_categories (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        Name TEXT NOT NULL UNIQUE,
        DefaultPriority INTEGER NOT NULL DEFAULT 3,
        IsActive INTEGER NOT NULL DEFAULT 1
    );

    CREATE TABLE triage_keywords (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        Keyword TEXT NOT NULL,
        TargetPriority INTEGER NOT NULL DEFAULT 1,
        IsNegativeMatch INTEGER NOT NULL DEFAULT 0,
        IsActive INTEGER NOT NULL DEFAULT 1
    );

    CREATE TABLE incident_reports (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        TicketCode TEXT NOT NULL UNIQUE,
        RoomId INTEGER NOT NULL REFERENCES rooms(Id),
        ReporterId INTEGER NOT NULL REFERENCES users(Id),
        CategoryId INTEGER NOT NULL REFERENCES equipment_categories(Id),
        Description TEXT NOT NULL,
        PreferredTimeSlot TEXT,
        ContractorName TEXT,
        TechnicianNote TEXT,
        ScheduledDate TEXT,
        StudentFeedback TEXT,
        FixedAt TEXT,
        ReviewDeadlineAt TEXT,
        AcceptedAt TEXT,
        ClosedAt TEXT,
        ImageSizeBytes INTEGER,
        AutoPriority INTEGER NOT NULL DEFAULT 3,
        FinalPriority INTEGER NOT NULL DEFAULT 3,
        Status INTEGER NOT NULL DEFAULT 1,
        IsEmergency INTEGER NOT NULL DEFAULT 0,
        RowVersion BLOB,
        MergedIntoId INTEGER REFERENCES incident_reports(Id),
        CreatedAt TEXT DEFAULT (datetime('now')),
        UpdatedAt TEXT DEFAULT (datetime('now'))
    );

    CREATE TABLE report_attachments (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        ReportId INTEGER NOT NULL REFERENCES incident_reports(Id) ON DELETE CASCADE,
        FileUrl TEXT NOT NULL,
        MediaType TEXT NOT NULL DEFAULT 'image/jpeg',
        FileSize INTEGER NOT NULL DEFAULT 0,
        StorageKey TEXT DEFAULT ''
    );

    CREATE TABLE report_status_logs (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        ReportId INTEGER NOT NULL REFERENCES incident_reports(Id) ON DELETE CASCADE,
        ActorId INTEGER NOT NULL REFERENCES users(Id),
        FromStatus INTEGER NOT NULL,
        ToStatus INTEGER NOT NULL,
        FromPriority INTEGER NOT NULL,
        ToPriority INTEGER NOT NULL,
        Note TEXT,
        CreatedAt TEXT DEFAULT (datetime('now')),
        EventType INTEGER NOT NULL DEFAULT 1,
        FieldName TEXT,
        OldValue TEXT,
        NewValue TEXT,
        SosAlertId INTEGER
    );

    CREATE TABLE vehicles (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        StudentMssv TEXT NOT NULL,
        LicensePlate TEXT NOT NULL,
        VehicleType TEXT NOT NULL,
        RegistrationImageUrl TEXT,
        Status INTEGER NOT NULL DEFAULT 1
    );

    CREATE TABLE parking_contracts (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        VehicleId INTEGER NOT NULL REFERENCES vehicles(Id),
        StudentMssv TEXT NOT NULL,
        StartDate TEXT NOT NULL,
        EndDate TEXT NOT NULL,
        MonthlyFee REAL NOT NULL DEFAULT 0,
        SePayCode TEXT,
        Status TEXT NOT NULL DEFAULT 'Active'
    );

    CREATE TABLE sos_alerts (
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        StudentMssv TEXT NOT NULL,
        RoomId INTEGER REFERENCES rooms(Id),
        SosType INTEGER NOT NULL DEFAULT 1,
        Status INTEGER NOT NULL DEFAULT 1,
        TriggeredAt TEXT NOT NULL DEFAULT (datetime('now')),
        AcknowledgedAt TEXT,
        DispatchedAt TEXT,
        DeliveredAt TEXT,
        AcknowledgedBy INTEGER,
        HandledBy TEXT,
        ResolvedAt TEXT,
        LastTriggeredAt TEXT,
        TriggerCount INTEGER NOT NULL DEFAULT 1,
        RequestDeduplicationKey TEXT
    );

    CREATE TABLE resident_import_audits (
        Id TEXT PRIMARY KEY,
        ImportedBy INTEGER NOT NULL REFERENCES users(Id),
        ImportedAt TEXT NOT NULL DEFAULT (datetime('now')),
        TotalRows INTEGER NOT NULL,
        AcceptedRows INTEGER NOT NULL,
        UpdatedRows INTEGER NOT NULL,
        RejectedRows INTEGER NOT NULL,
        RejectedReasonsJson TEXT NOT NULL DEFAULT '[]'
    );

    CREATE INDEX idx_users_student_code ON users(StudentCode);
    CREATE INDEX idx_users_email ON users(Email);
    CREATE INDEX idx_users_room_id ON users(RoomId);
    CREATE INDEX idx_rooms_building_id ON rooms(BuildingId);
    """)

    # Insert Buildings
    for b in buildings_list:
        cur.execute(
            """
            INSERT INTO buildings (Id, Code, Name, Area, DesignatedGender, TotalRooms, Capacity)
            VALUES (?, ?, ?, ?, ?, ?, ?)
        """,
            (
                b["id"],
                b["code"],
                b["name"],
                b["area"],
                b["designated_gender"],
                b["total_rooms"],
                b["capacity"],
            ),
        )

    # Insert Rooms
    for r in rooms_list:
        cur.execute(
            """
            INSERT INTO rooms (Id, BuildingId, RoomNumber, Floor, Capacity, CurrentOccupancy, QrToken, Amenities)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?)
        """,
            (
                r["id"],
                r["building_id"],
                r["room_number"],
                r["floor"],
                r["capacity"],
                r["current_occupancy"],
                r["qr_token"],
                r["amenities"],
            ),
        )

    # Insert Staff Users
    u_id = 1
    for s in staff_users:
        cur.execute(
            """
            INSERT INTO users (Id, StudentCode, FullName, Email, PasswordHash, Role, Status, MustChangePassword, SecurityStamp, Phone)
            VALUES (?, ?, ?, ?, ?, ?, 1, 0, ?, ?)
        """,
            (
                u_id,
                s["student_code"],
                s["full_name"],
                s["email"],
                default_pw_hash,
                s["role"],
                os.urandom(16).hex(),
                s["phone"],
            ),
        )
        u_id += 1

    # Insert Students
    import uuid
    for idx, st in enumerate(students, start=u_id):
        st["id"] = idx
        cur.execute(
            """
            INSERT INTO users (Id, StudentCode, FullName, Email, PasswordHash, Role, Status, MustChangePassword, SecurityStamp,
                               Gender, DateOfBirth, Phone, Cccd, Hometown, Ethnicity, ParentName, ParentPhone, RoomId)
            VALUES (?, ?, ?, ?, ?, 1, 1, 1, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
        """,
            (
                idx,
                st["student_code"],
                st["full_name"],
                st["email"],
                default_pw_hash,
                os.urandom(16).hex(),
                st["gender"],
                st["dob"],
                st["phone"],
                st["cccd"],
                st["hometown"],
                st["ethnicity"],
                st["parent_name"],
                st["parent_phone"],
                st["room_id"],
            ),
        )

        # Insert Room Assignment
        if st["room_id"]:
            cur.execute(
                """
                INSERT INTO room_assignments (Id, StudentMssv, RoomId, StartDate, Status)
                VALUES (?, ?, ?, '2026-09-01', 1)
            """,
                (str(uuid.uuid4()), st["student_code"], st["room_id"]),
            )

    # Insert Categories
    for c in categories:
        cur.execute(
            """
            INSERT INTO equipment_categories (Id, Name, DefaultPriority, IsActive)
            VALUES (?, ?, ?, ?)
        """,
            (c["id"], c["name"], c["default_priority"], 1 if c["is_active"] else 0),
        )

    # Insert Triage Keywords
    for kw, prio, is_neg in triage_keywords:
        cur.execute(
            """
            INSERT INTO triage_keywords (Keyword, TargetPriority, IsNegativeMatch, IsActive)
            VALUES (?, ?, ?, 1)
        """,
            (kw, prio, 1 if is_neg else 0),
        )

    # Insert Sample Incidents only when local staff & student accounts were explicitly seeded
    if staff_users and len(students) >= 11:
        sample_incidents = [
            {
                "id": 1,
                "ticket_code": "DF-1089",
                "room_id": 1,
                "reporter_id": len(staff_users) + 1,
                "category_id": 1,
                "description": "Ổ cắm điện góc bàn học nổ lẹt đẹt, tóe tia lửa khi cắm sạc laptop. Cả phòng đã chủ động ngắt aptomat để phòng ngừa.",
                "preferred_time_slot": "Chiều (13:30 - 17:00)",
                "auto_priority": 1,
                "final_priority": 1,
                "status": 1,
                "is_emergency": 1,
            },
            {
                "id": 2,
                "ticket_code": "DF-1088",
                "room_id": 2,
                "reporter_id": len(staff_users) + 2,
                "category_id": 2,
                "description": "Van nước bồn rửa mặt bị nứt, nước rò rỉ chảy lênh láng ra sàn nhà vệ sinh gây trơn trượt.",
                "preferred_time_slot": "Sáng (08:00 - 11:30)",
                "auto_priority": 2,
                "final_priority": 2,
                "status": 2,
                "is_emergency": 0,
            },
        ]

        for inc in sample_incidents:
            cur.execute(
                """
                INSERT INTO incident_reports (Id, TicketCode, RoomId, ReporterId, CategoryId, Description, PreferredTimeSlot, AutoPriority, FinalPriority, Status, IsEmergency, RowVersion)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
                (
                    inc["id"],
                    inc["ticket_code"],
                    inc["room_id"],
                    inc["reporter_id"],
                    inc["category_id"],
                    inc["description"],
                    inc["preferred_time_slot"],
                    inc["auto_priority"],
                    inc["final_priority"],
                    inc["status"],
                    inc["is_emergency"],
                    os.urandom(8),
                ),
            )

        sample_attachments = [
            {"id": 1, "report_id": 1, "file_url": "/uploads/incidents/df-1089_o-cam-chay.jpg", "media_type": "image/jpeg", "file_size": 245120, "storage_key": "att-001"},
            {"id": 2, "report_id": 2, "file_url": "/uploads/incidents/df-1088_van-nuoc-nut.jpg", "media_type": "image/jpeg", "file_size": 189440, "storage_key": "att-002"},
        ]
        for att in sample_attachments:
            cur.execute(
                """
                INSERT INTO report_attachments (Id, ReportId, FileUrl, MediaType, FileSize, StorageKey)
                VALUES (?, ?, ?, ?, ?, ?)
            """,
                (att["id"], att["report_id"], att["file_url"], att["media_type"], att["file_size"], att["storage_key"]),
            )

        sample_logs = [
            {"id": 1, "report_id": 1, "actor_id": len(staff_users) + 1, "from_status": 1, "to_status": 1, "from_priority": 1, "to_priority": 1, "note": "Sinh viên tạo báo cáo khẩn cấp qua ứng dụng Mobile"},
            {"id": 2, "report_id": 2, "actor_id": len(staff_users) + 2, "from_status": 1, "to_status": 1, "from_priority": 2, "to_priority": 2, "note": "Sinh viên tạo báo cáo sự cố qua ứng dụng Mobile"},
            {"id": 3, "report_id": 2, "actor_id": 1, "from_status": 1, "to_status": 2, "from_priority": 2, "to_priority": 2, "note": "Quản sinh tiếp nhận: Chiều nay 14h30 thợ nước sẽ lên phòng kiểm tra"},
        ]
        for log in sample_logs:
            cur.execute(
                """
                INSERT INTO report_status_logs (Id, ReportId, ActorId, FromStatus, ToStatus, FromPriority, ToPriority, Note)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
            """,
                (log["id"], log["report_id"], log["actor_id"], log["from_status"], log["to_status"], log["from_priority"], log["to_priority"], log["note"]),
            )

    cur.execute("PRAGMA foreign_keys = ON;")
    conn.commit()
    conn.close()
    print(f"SQLite database built successfully: {SQLITE_PATH}")

    # 2. GENERATE SQL SERVER SCRIPT (schema_sqlserver.sql)
    print(f"Generating SQL Server script: {SQLSERVER_PATH}...")

    def sql_str(val):
        if val is None or val == "":
            return "NULL"
        escaped = str(val).replace("'", "''")
        return f"N'{escaped}'"

    def sql_int(val):
        return "NULL" if val is None else str(val)

    with open(SQLSERVER_PATH, "w", encoding="utf-8") as f:
        f.write("""-- =============================================================================
-- DORMFIX - HỆ THỐNG QUẢN LÝ & BÁO CÁO SỰ CỐ THIẾT BỊ KÝ TÚC XÁ
-- Microsoft SQL Server / Azure SQL Schema & Data Seed
-- Sinh tự động từ dữ liệu nguồn 'DS TẠM TRÚ.xlsx'
-- Bổ sung cột Email sinh viên cú pháp: [mã sinh viên]@ms.ictu.edu.vn
-- =============================================================================

-- 0. DỌN DẸP BẢNG CŨ (NẾU TỒN TẠI)
IF OBJECT_ID('report_status_logs', 'U') IS NOT NULL DROP TABLE report_status_logs;
IF OBJECT_ID('report_attachments', 'U') IS NOT NULL DROP TABLE report_attachments;
IF OBJECT_ID('incident_reports', 'U') IS NOT NULL DROP TABLE incident_reports;
IF OBJECT_ID('triage_keywords', 'U') IS NOT NULL DROP TABLE triage_keywords;
IF OBJECT_ID('equipment_categories', 'U') IS NOT NULL DROP TABLE equipment_categories;
IF OBJECT_ID('room_assignments', 'U') IS NOT NULL DROP TABLE room_assignments;
IF OBJECT_ID('users', 'U') IS NOT NULL DROP TABLE users;
IF OBJECT_ID('rooms', 'U') IS NOT NULL DROP TABLE rooms;
IF OBJECT_ID('buildings', 'U') IS NOT NULL DROP TABLE buildings;

-- 1. BẢNG TÒA NHÀ KTX (BUILDINGS)
CREATE TABLE buildings (
    id INT IDENTITY(1,1) PRIMARY KEY,
    code NVARCHAR(20) NOT NULL UNIQUE,
    name NVARCHAR(100) NOT NULL,
    area INT NOT NULL DEFAULT 1,
    designated_gender INT NOT NULL DEFAULT 1,
    total_rooms INT NOT NULL DEFAULT 0,
    capacity INT NOT NULL DEFAULT 0
);

-- 2. BẢNG PHÒNG Ở (ROOMS)
CREATE TABLE rooms (
    id INT IDENTITY(1,1) PRIMARY KEY,
    building_id INT NOT NULL CONSTRAINT fk_rooms_buildings FOREIGN KEY REFERENCES buildings(id),
    room_number NVARCHAR(50) NOT NULL,
    floor INT NOT NULL DEFAULT 1,
    capacity INT NOT NULL DEFAULT 4,
    current_occupancy INT NOT NULL DEFAULT 0,
    qr_token NVARCHAR(100) NULL,
    status INT NOT NULL DEFAULT 1,
    amenities NVARCHAR(100) NULL,
    CONSTRAINT uq_building_room UNIQUE (building_id, room_number)
);

-- 3. BẢNG NGƯỜI DÙNG (USERS - Sinh viên, Quản sinh, Quản trị)
CREATE TABLE users (
    id INT IDENTITY(1,1) PRIMARY KEY,
    student_code NVARCHAR(50) NOT NULL UNIQUE,
    full_name NVARCHAR(200) NOT NULL,
    email NVARCHAR(100) NOT NULL,
    password_hash NVARCHAR(500) NOT NULL,
    role INT NOT NULL DEFAULT 1 CHECK (role IN (1, 2, 3, 4)),
    status INT NOT NULL DEFAULT 1 CHECK (status IN (1, 2, 3)),
    must_change_password BIT NOT NULL DEFAULT 1,
    security_stamp NVARCHAR(64) NOT NULL,
    gender INT NULL CHECK (gender IN (1, 2)),
    date_of_birth DATE NULL,
    phone NVARCHAR(50) NULL,
    cccd NVARCHAR(50) NULL,
    hometown NVARCHAR(255) NULL,
    ethnicity NVARCHAR(50) NULL,
    parent_name NVARCHAR(200) NULL,
    parent_phone NVARCHAR(50) NULL,
    nationality NVARCHAR(50) NULL DEFAULT N'Việt Nam',
    room_id INT NULL CONSTRAINT fk_users_rooms FOREIGN KEY REFERENCES rooms(id) ON DELETE SET NULL,
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
);

-- 4. BẢNG PHÂN CÔNG PHÒNG Ở (ROOM ASSIGNMENTS)
CREATE TABLE room_assignments (
    id INT IDENTITY(1,1) PRIMARY KEY,
    user_id INT NOT NULL CONSTRAINT fk_assign_user FOREIGN KEY REFERENCES users(id) ON DELETE CASCADE,
    student_code NVARCHAR(50) NOT NULL,
    room_id INT NOT NULL CONSTRAINT fk_assign_room FOREIGN KEY REFERENCES rooms(id),
    start_date DATE NOT NULL DEFAULT '2026-09-01',
    end_date DATE NULL,
    status INT NOT NULL DEFAULT 1
);

-- 5. BẢNG DANH MỤC THIẾT BỊ (EQUIPMENT CATEGORIES)
CREATE TABLE equipment_categories (
    id INT IDENTITY(1,1) PRIMARY KEY,
    name NVARCHAR(100) NOT NULL UNIQUE,
    default_priority INT NOT NULL DEFAULT 3 CHECK (default_priority IN (1, 2, 3)),
    is_active BIT NOT NULL DEFAULT 1
);

-- 6. BẢNG TỪ KHÓA PHÂN LOẠI TỰ ĐỘNG (TRIAGE KEYWORDS)
CREATE TABLE triage_keywords (
    id INT IDENTITY(1,1) PRIMARY KEY,
    keyword NVARCHAR(100) NOT NULL,
    target_priority INT NOT NULL DEFAULT 1 CHECK (target_priority IN (1, 2, 3)),
    is_negative_match BIT NOT NULL DEFAULT 0,
    is_active BIT NOT NULL DEFAULT 1
);

-- 7. BẢNG PHIẾU BÁO SỰ CỐ (INCIDENT REPORTS)
CREATE TABLE incident_reports (
    id INT IDENTITY(1,1) PRIMARY KEY,
    ticket_code NVARCHAR(50) NOT NULL UNIQUE,
    room_id INT NOT NULL CONSTRAINT fk_incidents_rooms FOREIGN KEY REFERENCES rooms(id),
    reporter_id INT NOT NULL CONSTRAINT fk_incidents_users FOREIGN KEY REFERENCES users(id),
    category_id INT NOT NULL CONSTRAINT fk_incidents_categories FOREIGN KEY REFERENCES equipment_categories(id),
    description NVARCHAR(MAX) NOT NULL,
    preferred_time_slot NVARCHAR(100) NULL,
    auto_priority INT NOT NULL DEFAULT 3 CHECK (auto_priority IN (1, 2, 3)),
    final_priority INT NOT NULL DEFAULT 3 CHECK (final_priority IN (1, 2, 3)),
    status INT NOT NULL DEFAULT 1 CHECK (status IN (1, 2, 3, 4)),
    is_emergency BIT NOT NULL DEFAULT 0,
    row_version ROWVERSION NOT NULL,
    merged_into_id INT NULL CONSTRAINT fk_incidents_merged FOREIGN KEY REFERENCES incident_reports(id),
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET(),
    updated_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
);

-- 8. BẢNG ẢNH ĐÍNH KÈM (REPORT ATTACHMENTS)
CREATE TABLE report_attachments (
    id INT IDENTITY(1,1) PRIMARY KEY,
    report_id INT NOT NULL CONSTRAINT fk_attachments_incidents FOREIGN KEY REFERENCES incident_reports(id) ON DELETE CASCADE,
    file_url NVARCHAR(500) NOT NULL,
    media_type NVARCHAR(50) NOT NULL DEFAULT 'image/jpeg',
    file_size BIGINT NOT NULL DEFAULT 0
);

-- 9. BẢNG LỊCH SỬ VẾT XỬ LÝ (REPORT STATUS LOGS)
CREATE TABLE report_status_logs (
    id INT IDENTITY(1,1) PRIMARY KEY,
    report_id INT NOT NULL CONSTRAINT fk_logs_incidents FOREIGN KEY REFERENCES incident_reports(id) ON DELETE CASCADE,
    actor_id INT NOT NULL CONSTRAINT fk_logs_users FOREIGN KEY REFERENCES users(id),
    from_status INT NOT NULL,
    to_status INT NOT NULL,
    from_priority INT NOT NULL,
    to_priority INT NOT NULL,
    note NVARCHAR(MAX) NULL,
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
);

-- CHỈ MỤC
CREATE INDEX idx_users_student_code ON users(student_code);
CREATE INDEX idx_users_email ON users(email);
CREATE INDEX idx_users_room_id ON users(room_id);
CREATE INDEX idx_rooms_building ON rooms(building_id);
CREATE INDEX idx_incidents_ticket ON incident_reports(ticket_code);
CREATE INDEX idx_incidents_status ON incident_reports(status);
CREATE INDEX idx_incidents_priority ON incident_reports(final_priority);

-- NẠP DỮ LIỆU
SET IDENTITY_INSERT buildings ON;
""")
        for b in buildings_list:
            f.write(
                f"INSERT INTO buildings (id, code, name, area, designated_gender, total_rooms, capacity) VALUES ({b['id']}, {sql_str(b['code'])}, {sql_str(b['name'])}, {b['area']}, {b['designated_gender']}, {b['total_rooms']}, {b['capacity']});\n"
            )
        f.write("SET IDENTITY_INSERT buildings OFF;\n\n")

        f.write("SET IDENTITY_INSERT rooms ON;\n")
        for r in rooms_list:
            f.write(
                f"INSERT INTO rooms (id, building_id, room_number, floor, capacity, current_occupancy, qr_token, amenities) VALUES ({r['id']}, {r['building_id']}, {sql_str(r['room_number'])}, {r['floor']}, {r['capacity']}, {r['current_occupancy']}, {sql_str(r['qr_token'])}, {sql_str(r['amenities'])});\n"
            )
        f.write("SET IDENTITY_INSERT rooms OFF;\n\n")

        f.write("SET IDENTITY_INSERT users ON;\n")
        for s in staff_users:
            f.write(
                f"INSERT INTO users (id, student_code, full_name, email, password_hash, role, status, must_change_password, security_stamp, phone) VALUES ({s['id']}, {sql_str(s['student_code'])}, {sql_str(s['full_name'])}, {sql_str(s['email'])}, {sql_str(default_pw_hash)}, {s['role']}, 1, 0, N'{os.urandom(16).hex()}', {sql_str(s['phone'])});\n"
            )

        for st in students:
            f.write(
                f"INSERT INTO users (id, student_code, full_name, email, password_hash, role, status, must_change_password, security_stamp, gender, date_of_birth, phone, cccd, hometown, ethnicity, parent_name, parent_phone, room_id) "
                f"VALUES ({st['id']}, {sql_str(st['student_code'])}, {sql_str(st['full_name'])}, {sql_str(st['email'])}, {sql_str(default_pw_hash)}, 1, 1, 1, N'{os.urandom(16).hex()}', {sql_int(st['gender'])}, {sql_str(st['dob'])}, {sql_str(st['phone'])}, {sql_str(st['cccd'])}, {sql_str(st['hometown'])}, {sql_str(st['ethnicity'])}, {sql_str(st['parent_name'])}, {sql_str(st['parent_phone'])}, {sql_int(st['room_id'])});\n"
            )
        f.write("SET IDENTITY_INSERT users OFF;\n\n")

        f.write("SET IDENTITY_INSERT room_assignments ON;\n")
        assign_id = 1
        for st in students:
            if st["room_id"]:
                f.write(
                    f"INSERT INTO room_assignments (id, user_id, student_code, room_id, start_date, status) VALUES ({assign_id}, {st['id']}, {sql_str(st['student_code'])}, {st['room_id']}, '2026-09-01', 1);\n"
                )
                assign_id += 1
        f.write("SET IDENTITY_INSERT room_assignments OFF;\n\n")

        f.write("SET IDENTITY_INSERT equipment_categories ON;\n")
        for c in categories:
            f.write(
                f"INSERT INTO equipment_categories (id, name, default_priority, is_active) VALUES ({c['id']}, {sql_str(c['name'])}, {c['default_priority']}, 1);\n"
            )
        f.write("SET IDENTITY_INSERT equipment_categories OFF;\n\n")

        f.write("SET IDENTITY_INSERT triage_keywords ON;\n")
        for kidx, (kw, prio, is_neg) in enumerate(triage_keywords, start=1):
            f.write(
                f"INSERT INTO triage_keywords (id, keyword, target_priority, is_negative_match, is_active) VALUES ({kidx}, {sql_str(kw)}, {prio}, {1 if is_neg else 0}, 1);\n"
            )
        f.write("SET IDENTITY_INSERT triage_keywords OFF;\n\n")

        f.write("SET IDENTITY_INSERT incident_reports ON;\n")
        f.write("INSERT INTO incident_reports (id, ticket_code, room_id, reporter_id, category_id, description, preferred_time_slot, auto_priority, final_priority, status, is_emergency) VALUES "
                "(1, N'DF-1089', 1, 4, 1, N'Ổ cắm điện góc bàn học nổ lẹt đẹt, tóe tia lửa khi cắm sạc laptop. Cả phòng đã chủ động ngắt aptomat để phòng ngừa.', N'Chiều (13:30 - 17:00)', 1, 1, 1, 1),\n"
                "(2, N'DF-1088', 2, 11, 2, N'Van nước bồn rửa mặt bị nứt, nước rò rỉ chảy lênh láng ra sàn nhà vệ sinh gây trơn trượt.', N'Sáng (08:00 - 11:30)', 2, 2, 2, 0);\n")
        f.write("SET IDENTITY_INSERT incident_reports OFF;\n\n")

        f.write("SET IDENTITY_INSERT report_attachments ON;\n")
        f.write("INSERT INTO report_attachments (id, report_id, file_url, media_type, file_size) VALUES "
                "(1, 1, N'/uploads/incidents/df-1089_o-cam-chay.jpg', N'image/jpeg', 245120),\n"
                "(2, 2, N'/uploads/incidents/df-1088_van-nuoc-nut.jpg', N'image/jpeg', 189440);\n")
        f.write("SET IDENTITY_INSERT report_attachments OFF;\n\n")

        f.write("SET IDENTITY_INSERT report_status_logs ON;\n")
        f.write("INSERT INTO report_status_logs (id, report_id, actor_id, from_status, to_status, from_priority, to_priority, note) VALUES "
                "(1, 1, 4, 1, 1, 1, 1, N'Sinh viên tạo báo cáo khẩn cấp qua ứng dụng Mobile'),\n"
                "(2, 2, 11, 1, 1, 2, 2, N'Sinh viên tạo báo cáo sự cố qua ứng dụng Mobile'),\n"
                "(3, 2, 2, 1, 2, 2, 2, N'Quản sinh An tiếp nhận: Chiều nay 14h30 thợ nước sẽ lên phòng kiểm tra');\n")
        f.write("SET IDENTITY_INSERT report_status_logs OFF;\n")

    print(f"SQL Server script generated successfully: {SQLSERVER_PATH}")

    # 3. GENERATE POSTGRESQL SCRIPT (schema_postgresql.sql)
    print(f"Generating PostgreSQL script: {POSTGRES_PATH}...")
    with open(POSTGRES_PATH, "w", encoding="utf-8") as f:
        f.write("""-- =============================================================================
-- DORMFIX - HỆ THỐNG QUẢN LÝ & BÁO CÁO SỰ CỐ THIẾT BỊ KÝ TÚC XÁ
-- PostgreSQL Database Schema & Data Seed
-- Sinh tự động từ dữ liệu nguồn 'DS TẠM TRÚ.xlsx'
-- Bổ sung cột Email sinh viên cú pháp: [mã sinh viên]@ms.ictu.edu.vn
-- =============================================================================

-- 0. DỌN DẸP BẢNG CŨ
DROP TABLE IF EXISTS report_status_logs CASCADE;
DROP TABLE IF EXISTS report_attachments CASCADE;
DROP TABLE IF EXISTS incident_reports CASCADE;
DROP TABLE IF EXISTS triage_keywords CASCADE;
DROP TABLE IF EXISTS equipment_categories CASCADE;
DROP TABLE IF EXISTS room_assignments CASCADE;
DROP TABLE IF EXISTS users CASCADE;
DROP TABLE IF EXISTS rooms CASCADE;
DROP TABLE IF EXISTS buildings CASCADE;

-- 1. BẢNG TÒA NHÀ KTX (BUILDINGS)
CREATE TABLE buildings (
    id SERIAL PRIMARY KEY,
    code VARCHAR(20) NOT NULL UNIQUE,
    name VARCHAR(100) NOT NULL,
    area INT NOT NULL DEFAULT 1,
    designated_gender INT NOT NULL DEFAULT 1,
    total_rooms INT NOT NULL DEFAULT 0,
    capacity INT NOT NULL DEFAULT 0
);

-- 2. BẢNG PHÒNG Ở (ROOMS)
CREATE TABLE rooms (
    id SERIAL PRIMARY KEY,
    building_id INT NOT NULL REFERENCES buildings(id) ON DELETE RESTRICT,
    room_number VARCHAR(50) NOT NULL,
    floor INT NOT NULL DEFAULT 1,
    capacity INT NOT NULL DEFAULT 4,
    current_occupancy INT NOT NULL DEFAULT 0,
    qr_token VARCHAR(100) NULL,
    status INT NOT NULL DEFAULT 1,
    amenities VARCHAR(100) NULL,
    CONSTRAINT uq_building_room UNIQUE (building_id, room_number)
);

-- 3. BẢNG NGƯỜI DÙNG (USERS)
CREATE TABLE users (
    id SERIAL PRIMARY KEY,
    student_code VARCHAR(50) NOT NULL UNIQUE,
    full_name VARCHAR(200) NOT NULL,
    email VARCHAR(100) NOT NULL,
    password_hash VARCHAR(500) NOT NULL,
    role INT NOT NULL DEFAULT 1 CHECK (role IN (1, 2, 3, 4)),
    status INT NOT NULL DEFAULT 1 CHECK (status IN (1, 2, 3)),
    must_change_password BOOLEAN NOT NULL DEFAULT TRUE,
    security_stamp VARCHAR(64) NOT NULL,
    gender INT NULL CHECK (gender IN (1, 2)),
    date_of_birth DATE NULL,
    phone VARCHAR(50) NULL,
    cccd VARCHAR(50) NULL,
    hometown VARCHAR(255) NULL,
    ethnicity VARCHAR(50) NULL,
    parent_name VARCHAR(200) NULL,
    parent_phone VARCHAR(50) NULL,
    nationality VARCHAR(50) NULL DEFAULT 'Việt Nam',
    room_id INT NULL REFERENCES rooms(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 4. BẢNG PHÂN CÔNG PHÒNG Ở (ROOM ASSIGNMENTS)
CREATE TABLE room_assignments (
    id SERIAL PRIMARY KEY,
    user_id INT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    student_code VARCHAR(50) NOT NULL,
    room_id INT NOT NULL REFERENCES rooms(id),
    start_date DATE NOT NULL DEFAULT '2026-09-01',
    end_date DATE NULL,
    status INT NOT NULL DEFAULT 1
);

-- 5. BẢNG DANH MỤC THIẾT BỊ (EQUIPMENT CATEGORIES)
CREATE TABLE equipment_categories (
    id SERIAL PRIMARY KEY,
    name VARCHAR(100) NOT NULL UNIQUE,
    default_priority INT NOT NULL DEFAULT 3 CHECK (default_priority IN (1, 2, 3)),
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

-- 6. BẢNG TỪ KHÓA PHÂN LOẠI TỰ ĐỘNG (TRIAGE KEYWORDS)
CREATE TABLE triage_keywords (
    id SERIAL PRIMARY KEY,
    keyword VARCHAR(100) NOT NULL,
    target_priority INT NOT NULL DEFAULT 1 CHECK (target_priority IN (1, 2, 3)),
    is_negative_match BOOLEAN NOT NULL DEFAULT FALSE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

-- 7. BẢNG PHIẾU BÁO SỰ CỐ (INCIDENT REPORTS)
CREATE TABLE incident_reports (
    id SERIAL PRIMARY KEY,
    ticket_code VARCHAR(50) NOT NULL UNIQUE,
    room_id INT NOT NULL REFERENCES rooms(id) ON DELETE RESTRICT,
    reporter_id INT NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
    category_id INT NOT NULL REFERENCES equipment_categories(id) ON DELETE RESTRICT,
    description TEXT NOT NULL,
    preferred_time_slot VARCHAR(100) NULL,
    auto_priority INT NOT NULL DEFAULT 3 CHECK (auto_priority IN (1, 2, 3)),
    final_priority INT NOT NULL DEFAULT 3 CHECK (final_priority IN (1, 2, 3)),
    status INT NOT NULL DEFAULT 1 CHECK (status IN (1, 2, 3, 4)),
    is_emergency BOOLEAN NOT NULL DEFAULT FALSE,
    row_version BYTEA NULL,
    merged_into_id INT NULL REFERENCES incident_reports(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 8. BẢNG ẢNH ĐÍNH KÈM (REPORT ATTACHMENTS)
CREATE TABLE report_attachments (
    id SERIAL PRIMARY KEY,
    report_id INT NOT NULL REFERENCES incident_reports(id) ON DELETE CASCADE,
    file_url VARCHAR(500) NOT NULL,
    media_type VARCHAR(50) NOT NULL DEFAULT 'image/jpeg',
    file_size BIGINT NOT NULL DEFAULT 0
);

-- 9. BẢNG LỊCH SỬ VẾT XỬ LÝ (REPORT STATUS LOGS)
CREATE TABLE report_status_logs (
    id SERIAL PRIMARY KEY,
    report_id INT NOT NULL REFERENCES incident_reports(id) ON DELETE CASCADE,
    actor_id INT NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
    from_status INT NOT NULL,
    to_status INT NOT NULL,
    from_priority INT NOT NULL,
    to_priority INT NOT NULL,
    note TEXT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- CHỈ MỤC
CREATE INDEX idx_users_student_code ON users(student_code);
CREATE INDEX idx_users_email ON users(email);
CREATE INDEX idx_users_room_id ON users(room_id);
CREATE INDEX idx_rooms_building ON rooms(building_id);
CREATE INDEX idx_incidents_ticket ON incident_reports(ticket_code);
CREATE INDEX idx_incidents_status ON incident_reports(status);

-- NẠP DỮ LIỆU
""")
        for b in buildings_list:
            f.write(
                f"INSERT INTO buildings (id, code, name, area, designated_gender, total_rooms, capacity) VALUES ({b['id']}, '{b['code']}', '{b['name']}', {b['area']}, {b['designated_gender']}, {b['total_rooms']}, {b['capacity']});\n"
            )
        f.write(
            f"SELECT setval('buildings_id_seq', {len(buildings_list)}, true);\n\n"
        )

        for r in rooms_list:
            f.write(
                f"INSERT INTO rooms (id, building_id, room_number, floor, capacity, current_occupancy, qr_token, amenities) VALUES ({r['id']}, {r['building_id']}, '{r['room_number']}', {r['floor']}, {r['capacity']}, {r['current_occupancy']}, '{r['qr_token']}', '{r['amenities']}');\n"
            )
        f.write(f"SELECT setval('rooms_id_seq', {len(rooms_list)}, true);\n\n")

        for s in staff_users:
            f.write(
                f"INSERT INTO users (id, student_code, full_name, email, password_hash, role, status, must_change_password, security_stamp, phone) VALUES ({s['id']}, '{s['student_code']}', '{s['full_name']}', '{s['email']}', '{default_pw_hash}', {s['role']}, 1, FALSE, '{os.urandom(16).hex()}', '{s['phone']}');\n"
            )

        for st in students:
            dob_val = f"'{st['dob']}'" if st["dob"] else "NULL"
            f.write(
                f"INSERT INTO users (id, student_code, full_name, email, password_hash, role, status, must_change_password, security_stamp, gender, date_of_birth, phone, cccd, hometown, ethnicity, parent_name, parent_phone, room_id) "
                f"VALUES ({st['id']}, '{st['student_code']}', '{st['full_name'].replace("'", "''")}', '{st['email']}', '{default_pw_hash}', 1, 1, TRUE, '{os.urandom(16).hex()}', {sql_int(st['gender'])}, {dob_val}, '{st['phone']}', '{st['cccd']}', '{st['hometown'].replace("'", "''")}', '{st['ethnicity'].replace("'", "''")}', '{st['parent_name'].replace("'", "''")}', '{st['parent_phone']}', {sql_int(st['room_id'])});\n"
            )
        total_users = len(staff_users) + len(students)
        f.write(f"SELECT setval('users_id_seq', {total_users}, true);\n\n")

        assign_id = 1
        for st in students:
            if st["room_id"]:
                f.write(
                    f"INSERT INTO room_assignments (id, user_id, student_code, room_id, start_date, status) VALUES ({assign_id}, {st['id']}, '{st['student_code']}', {st['room_id']}, '2026-09-01', 1);\n"
                )
                assign_id += 1
        f.write(
            f"SELECT setval('room_assignments_id_seq', {assign_id - 1}, true);\n\n"
        )

        for c in categories:
            f.write(
                f"INSERT INTO equipment_categories (id, name, default_priority, is_active) VALUES ({c['id']}, '{c['name']}', {c['default_priority']}, TRUE);\n"
            )
        f.write(
            f"SELECT setval('equipment_categories_id_seq', {len(categories)}, true);\n\n"
        )

        for kidx, (kw, prio, is_neg) in enumerate(triage_keywords, start=1):
            f.write(
                f"INSERT INTO triage_keywords (id, keyword, target_priority, is_negative_match, is_active) VALUES ({kidx}, '{kw}', {prio}, {'TRUE' if is_neg else 'FALSE'}, TRUE);\n"
            )
        f.write(
            f"SELECT setval('triage_keywords_id_seq', {len(triage_keywords)}, true);\n\n"
        )

        f.write("INSERT INTO incident_reports (id, ticket_code, room_id, reporter_id, category_id, description, preferred_time_slot, auto_priority, final_priority, status, is_emergency) VALUES "
                "(1, 'DF-1089', 1, 4, 1, 'Ổ cắm điện góc bàn học nổ lẹt đẹt, tóe tia lửa khi cắm sạc laptop. Cả phòng đã chủ động ngắt aptomat để phòng ngừa.', 'Chiều (13:30 - 17:00)', 1, 1, 1, TRUE),\n"
                "(2, 'DF-1088', 2, 11, 2, 'Van nước bồn rửa mặt bị nứt, nước rò rỉ chảy lênh láng ra sàn nhà vệ sinh gây trơn trượt.', 'Sáng (08:00 - 11:30)', 2, 2, 2, FALSE);\n"
                "SELECT setval('incident_reports_id_seq', 2, true);\n\n")

        f.write("INSERT INTO report_attachments (id, report_id, file_url, media_type, file_size) VALUES "
                "(1, 1, '/uploads/incidents/df-1089_o-cam-chay.jpg', 'image/jpeg', 245120),\n"
                "(2, 2, '/uploads/incidents/df-1088_van-nuoc-nut.jpg', 'image/jpeg', 189440);\n"
                "SELECT setval('report_attachments_id_seq', 2, true);\n\n")

        f.write("INSERT INTO report_status_logs (id, report_id, actor_id, from_status, to_status, from_priority, to_priority, note) VALUES "
                "(1, 1, 4, 1, 1, 1, 1, 'Sinh viên tạo báo cáo khẩn cấp qua ứng dụng Mobile'),\n"
                "(2, 2, 11, 1, 1, 2, 2, 'Sinh viên tạo báo cáo sự cố qua ứng dụng Mobile'),\n"
                "(3, 2, 2, 1, 2, 2, 2, 'Quản sinh An tiếp nhận: Chiều nay 14h30 thợ nước sẽ lên phòng kiểm tra');\n"
                "SELECT setval('report_status_logs_id_seq', 3, true);\n")

    print(f"PostgreSQL script generated successfully: {POSTGRES_PATH}")

    # 4. GENERATE RESIDENCY TOPOLOGY JSON (residency-topology.json)
    print(f"Generating Residency Topology JSON: {TOPOLOGY_PATH}...")
    gender_map = {1: "Male", 2: "Female"}
    area_map = {1: "South", 2: "North"}

    topology_buildings = []
    for b in buildings_list:
        b_code = b["code"]
        b_rooms = [r for r in rooms_list if r["building_code"] == b_code]
        topology_buildings.append(
            {
                "code": b_code,
                "name": b["name"],
                "area": area_map.get(b["area"], "South"),
                "designatedGender": gender_map.get(
                    b["designated_gender"], "Male"
                ),
                "rooms": [
                    {
                        "roomNumber": r["room_number"],
                        "floor": r["floor"],
                        "capacity": r["capacity"],
                    }
                    for r in b_rooms
                ],
            }
        )

    topology_doc = {
        "approved": True,
        "approvedBy": "Warden Nguyễn Văn An",
        "approvedAt": datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%SZ"),
        "buildings": topology_buildings,
    }

    with open(TOPOLOGY_PATH, "w", encoding="utf-8") as f:
        json.dump(topology_doc, f, ensure_ascii=False, indent=2)
    print(f"Residency Topology JSON saved: {TOPOLOGY_PATH}")

    print("\n" + "=" * 60)
    print("DATABASE BUILD COMPLETED SUCCESSFULLY!")
    print(f"  - Total Buildings: {len(buildings_list)} (A1 - A11)")
    print(f"  - Total Rooms: {len(rooms_list)}")
    print(f"  - Total Students: {len(students)}")
    print(f"  - Total Accounts (including Staff): {len(students) + 3}")
    print(
        f"  - Student Email Syntax: [student_code]@ms.ictu.edu.vn (e.g. {students[0]['email']})"
    )
    print(f"  - SQLite DB: {SQLITE_PATH}")
    print(f"  - SQL Server DDL: {SQLSERVER_PATH}")
    print(f"  - PostgreSQL DDL: {POSTGRES_PATH}")
    print(f"  - Topology JSON: {TOPOLOGY_PATH}")
    print("=" * 60)


if __name__ == "__main__":
    main()
