import { expect, test, type APIRequestContext } from '@playwright/test';
import { randomBytes, randomUUID } from 'node:crypto';
import { DatabaseSync } from 'node:sqlite';
import { createEphemeralStrongPassword, getE2ePassword } from './e2e-config';

const password = getE2ePassword();

test('anonymous users are blocked from protected account and incident endpoints', async ({ request }) => {
  const attempts = [
    request.get('/api/auth/me'),
    request.get('/api/incidents'),
    request.get('/api/incidents/1'),
    request.post('/api/incidents', {
      multipart: { categoryId: '1', description: 'Anonymous access audit' },
    }),
    request.post('/api/sos/trigger', { data: { sosType: 3 } }),
    request.post('/api/auth/reset-password', {
      data: { studentCode: '20224567', newPassword: createEphemeralStrongPassword() },
    }),
    request.put('/api/incidents/1/status', {
      data: { newStatus: 2, note: 'Authorization audit', rowVersion: '' },
    }),
  ];

  const responses = await Promise.all(attempts);
  expect(responses.map((response) => response.status())).toEqual([401, 401, 401, 401, 401, 401, 401]);
});

test('students cannot use warden-only password or incident management operations', async ({ request }) => {
  const token = await signIn(request, '20210001');
  const headers = bearer(token);

  const responses = await Promise.all([
    request.post('/api/auth/reset-password', {
      headers,
      data: { studentCode: '20224567', newPassword: createEphemeralStrongPassword() },
    }),
    request.get('/api/residents/buildings/A1/rooms', { headers }),
    request.post('/api/residents/checkout', {
      headers,
      data: { studentCode: '20224567', inspectionNote: 'Authorization audit' },
    }),
    request.get('/api/sos/active', { headers }),
  ]);

  expect(responses.map((response) => response.status())).toEqual([403, 403, 403, 403]);
});

test('students cannot read a report from another room, including by ID or list filter', async ({ request }) => {
  const description = `Cross-room read audit ${Date.now()}`;
  const incidentId = seedIncident('20210001', 'A1', '101', description);

  const otherStudentToken = await signIn(request, '20224567');
  const otherStudentHeaders = bearer(otherStudentToken);
  const details = await request.get(`/api/incidents/${incidentId}`, {
    headers: otherStudentHeaders,
  });
  const list = await request.get('/api/incidents', { headers: otherStudentHeaders });
  const roomId = await getRoomId(request, 'A1', '101');
  const filteredList = await request.get(`/api/incidents?roomId=${roomId}`, {
    headers: otherStudentHeaders,
  });

  expect(details.status()).toBe(403);
  expect(list.status()).toBe(200);
  expect(JSON.stringify((await list.json()).data)).not.toContain(description);
  expect(filteredList.status()).toBe(200);
  expect(JSON.stringify((await filteredList.json()).data)).not.toContain(description);
});

test('wardens can read and advance a student report across rooms', async ({ request }) => {
  const incidentId = seedIncident('20210001', 'A1', '101', `Warden access audit ${Date.now()}`);

  const wardenToken = await signIn(request, 'QS001');
  const headers = bearer(wardenToken);
  const details = await request.get(`/api/incidents/${incidentId}`, { headers });
  expect(details.status()).toBe(200);

  const incident = (await details.json()).data;
  const updated = await request.put(`/api/incidents/${incident.id}/status`, {
    headers,
    data: { newStatus: 2, note: 'Access audit status transition', rowVersion: incident.rowVersion },
  });
  expect(updated.status()).toBe(200);
});

test('room directory is publicly readable and includes QR tokens', async ({ request }) => {
  const response = await request.get('/api/rooms');
  expect(response.status()).toBe(200);

  const rooms = (await response.json()).data;
  expect(rooms.length).toBeGreaterThan(0);
  expect(rooms.some((room: { qrToken?: string }) => Boolean(room.qrToken))).toBe(true);
});

test('incident submission ignores a client room and uses the assigned room', async ({ request }) => {
  const token = await signIn(request, '20210001');
  const assignedRoomId = await getRoomId(request, 'A1', '101');
  const otherRoomId = await getRoomId(request, 'A2', '101');
  const response = await request.post('/api/incidents', {
    headers: bearer(token),
    multipart: {
      RoomId: String(otherRoomId),
      CategoryId: '1',
      Description: `Cross-room write audit ${Date.now()}`,
      PreferredTimeSlot: 'Bất kỳ lúc nào',
    },
  });

  expect(response.status(), await response.text()).toBe(201);
  expect((await response.json()).data.roomId).toBe(assignedRoomId);
});

test('SOS trigger ignores a client room and uses the assigned room', async ({ request }) => {
  const token = await signIn(request, '20210001');
  const assignedRoomId = await getRoomId(request, 'A1', '101');
  const otherRoomId = await getRoomId(request, 'A2', '101');
  const response = await request.post('/api/sos/trigger', {
    headers: bearer(token),
    data: { sosType: 3, roomId: otherRoomId, note: 'Isolated access-control audit' },
  });

  expect(response.status()).toBe(202);
  expect((await response.json()).data.roomId).toBe(assignedRoomId);
});

async function signIn(request: APIRequestContext, studentCode: string): Promise<string> {
  const response = await request.post('/api/auth/login', {
    data: { studentCode, password },
  });
  expect(response.status()).toBe(200);
  return (await response.json()).data.token as string;
}

function seedIncident(studentCode: string, buildingCode: string, roomNumber: string, description: string): number {
  const databasePath = process.env.DORMFIX_PLAYWRIGHT_DB_PATH;
  if (!databasePath) throw new Error('The isolated Playwright SQLite path was not configured.');

  const database = new DatabaseSync(databasePath);
  try {
    const reporter = database
      .prepare('SELECT Id AS id FROM users WHERE StudentCode = ?')
      .get(studentCode) as { id: number } | undefined;
    const room = database
      .prepare(`
        SELECT r.Id AS id
        FROM rooms AS r
        INNER JOIN buildings AS b ON b.Id = r.BuildingId
        WHERE b.Code = ? AND r.RoomNumber = ?
      `)
      .get(buildingCode, roomNumber) as { id: number } | undefined;
    const category = database
      .prepare('SELECT Id AS id FROM equipment_categories WHERE Name = ?')
      .get('Điện') as { id: number } | undefined;

    if (!reporter || !room || !category) throw new Error('Required seeded access-control fixture data is missing.');

    const now = new Date().toISOString();
    const result = database
      .prepare(`
        INSERT INTO incident_reports (
          TicketCode, RoomId, ReporterId, CategoryId, Description, PreferredTimeSlot,
          AutoPriority, FinalPriority, Status, IsEmergency, RowVersion, CreatedAt, UpdatedAt
        ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      `)
      .run(
        `E2E-SEC-${randomUUID()}`,
        room.id,
        reporter.id,
        category.id,
        description,
        'Bất kỳ lúc nào',
        3,
        3,
        1,
        0,
        randomBytes(16),
        now,
        now,
      );

    return Number(result.lastInsertRowid);
  } finally {
    database.close();
  }
}

async function getRoomId(request: APIRequestContext, buildingCode: string, roomNumber: string): Promise<number> {
  const response = await request.get(`/api/rooms?buildingCode=${buildingCode}`);
  expect(response.status()).toBe(200);
  const rooms = (await response.json()).data as Array<{
    id: number;
    roomNumber: string;
    buildingCode: string;
  }>;
  const room = rooms.find((candidate) => candidate.roomNumber === roomNumber);
  expect(room).toBeDefined();
  return room!.id;
}

function bearer(token: string): { Authorization: string } {
  return { Authorization: `Bearer ${token}` };
}
