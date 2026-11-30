#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
DormFix Database Quick Viewer
Usage:
    python scripts/query_db.py                  # Xem tổng quan tất cả các bảng
    python scripts/query_db.py users 5          # Xem 5 dòng bảng users
    python scripts/query_db.py rooms            # Xem bảng rooms
    python scripts/query_db.py find <MSSV>       # Tìm sinh viên theo MSSV hoặc Tên
"""

import sys
import os
import sqlite3

DB_PATH = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "database", "dormfix.db")

def show_overview():
    conn = sqlite3.connect(DB_PATH)
    cur = conn.cursor()
    print("=" * 65)
    print("📊 TỔNG QUAN CƠ SỞ DỮ LIỆU DORMFIX (database/dormfix.db)")
    print("=" * 65)
    
    tables = cur.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;").fetchall()
    print(f"{'STT':<4} | {'Tên Bảng (Table)':<25} | {'Số Bản Ghi':<12} | {'Mô Tả / Nội Dung'}")
    print("-" * 65)
    
    desc_map = {
        "buildings": "11 Tòa KTX (A1 - A11), số phòng, sức chứa",
        "rooms": "177 Phòng KTX, tầng (0=Hầm, 1-3), tiện nghi",
        "users": "1.092 Tài khoản (1.089 SV + 3 Quản lý/Quản sinh)",
        "room_assignments": "1.089 Phân công cư trú SV vào từng phòng",
        "equipment_categories": "6 Danh mục thiết bị (Điện, Nước...)",
        "triage_keywords": "17 Từ khóa tự động phân loại mức khẩn cấp",
        "incident_reports": "Phiếu báo hỏng sự cố thiết bị",
        "report_attachments": "Ảnh đính kèm phiếu báo",
        "report_status_logs": "Lịch sử cập nhật trạng thái phiếu",
        "sqlite_sequence": "Bảng hệ thống tự tăng ID"
    }
    
    for idx, (t_name,) in enumerate(tables, start=1):
        count = cur.execute(f"SELECT COUNT(*) FROM {t_name}").fetchone()[0]
        desc = desc_map.get(t_name, "")
        print(f"{idx:<4} | {t_name:<25} | {count:<12} | {desc}")
        
    print("-" * 65)
    print("💡 Gợi ý lệnh xem chi tiết:")
    print("   python scripts/query_db.py users 5          -> Xem 5 dòng bảng users")
    print("   python scripts/query_db.py rooms 10         -> Xem 10 dòng bảng rooms")
    print("   python scripts/query_db.py find <tên/mssv>  -> Tìm thông tin sinh viên")
    conn.close()

def show_table(table_name, limit=10):
    conn = sqlite3.connect(DB_PATH)
    cur = conn.cursor()
    try:
        cur.execute(f"PRAGMA table_info({table_name});")
        columns = [col[1] for col in cur.fetchall()]
        if not columns:
            print(f"❌ Không tìm thấy bảng '{table_name}'.")
            return
            
        cur.execute(f"SELECT * FROM {table_name} LIMIT {limit};")
        rows = cur.fetchall()
        
        print(f"\n📋 DỮ LIỆU BẢNG: {table_name} (Top {len(rows)} bản ghi)")
        print("=" * 80)
        print("Các cột:", " | ".join(columns))
        print("-" * 80)
        for r in rows:
            print(r)
    finally:
        conn.close()

def find_student(keyword):
    conn = sqlite3.connect(DB_PATH)
    cur = conn.cursor()
    query = """
        SELECT u.student_code, u.full_name, u.email, u.phone, b.code, r.room_number, r.floor, r.amenities
        FROM users u
        LEFT JOIN rooms r ON u.room_id = r.id
        LEFT JOIN buildings b ON r.building_id = b.id
        WHERE u.student_code LIKE ? OR u.full_name LIKE ?
        LIMIT 10;
    """
    pattern = f"%{keyword}%"
    rows = cur.execute(query, (pattern, pattern)).fetchall()
    print(f"\n🔍 KẾT QUẢ TÌM KIẾM CHO: '{keyword}' ({len(rows)} kết quả)")
    print("=" * 85)
    for r in rows:
        floor_str = "Tầng Hầm" if r[6] == 0 else f"Tầng {r[6]}"
        print(f"• MSSV: {r[0]} | Tên: {r[1]} | Email: {r[2]}")
        print(f"  Phòng: Tòa {r[4]} - Phòng {r[5]} ({floor_str} - {r[7]}) | SĐT: {r[3]}")
        print("-" * 85)
    conn.close()

if __name__ == "__main__":
    if len(sys.argv) == 1:
        show_overview()
    elif sys.argv[1] == "find" and len(sys.argv) > 2:
        find_student(sys.argv[2])
    else:
        tbl = sys.argv[1]
        lim = int(sys.argv[2]) if len(sys.argv) > 2 else 10
        show_table(tbl, lim)
