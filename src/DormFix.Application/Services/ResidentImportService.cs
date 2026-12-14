using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Interfaces;
using DormFix.Application.Validators;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Application.Services;

public sealed class ResidentImportService
{
    private const int MaximumImportRows = 1200;
    private static readonly string[] RequiredBuildingCodes = Enumerable.Range(1, 11).Select(i => $"A{i}").ToArray();

    private readonly IDormFixDbContext _context;
    private readonly IResidentWorkbookReader _workbookReader;
    private readonly ResidentCredentialService _credentialService;
    private readonly IResidentCredentialEmailSender _emailSender;
    private readonly ResidentImportRowValidator _rowValidator = new();

    public ResidentImportService(
        IDormFixDbContext context,
        IResidentWorkbookReader workbookReader,
        ResidentCredentialService credentialService,
        IResidentCredentialEmailSender emailSender,
        bool credentialIssuanceApproved = true)
    {
        _context = context;
        _workbookReader = workbookReader;
        _credentialService = credentialService;
        _emailSender = emailSender;
        _ = credentialIssuanceApproved;
    }

    public async Task<ResidentImportPreviewDto> PreviewAsync(Stream workbook, CancellationToken cancellationToken = default)
    {
        var rows = await _workbookReader.ReadAsync(workbook, cancellationToken);
        return await PreviewRowsAsync(rows, cancellationToken);
    }

    public async Task<ResidentImportCommitResult> CommitAsync(
        Stream workbook,
        int importedBy,
        CancellationToken cancellationToken = default)
    {
        var rows = await _workbookReader.ReadAsync(workbook, cancellationToken);
        var preview = await PreviewRowsAsync(rows, cancellationToken);

        if (!preview.TopologyApproved)
        {
            throw new InvalidOperationException(preview.BlockingReason ?? "Danh mục phòng chưa được duyệt.");
        }
        if (!preview.CanCommit)
        {
            if (preview.TopologyApproved && preview.Errors.Count > 0)
                await RecordRejectedImportAsync(rows, importedBy, preview, cancellationToken);
            throw new ResidentImportValidationException(preview);
        }

        var credentials = new List<(string Email, string StudentCode, string Password)>();
        var createdCount = 0;
        var updatedCount = 0;
        var rejectedReasons = preview.Errors.Select(error => new { error.RowNumber, error.ErrorCode }).ToArray();

        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            // Re-read under the serializable transaction so concurrent imports cannot overbook a room.
            var currentPreview = await PreviewRowsAsync(rows, ct);
            if (!currentPreview.CanCommit)
            {
                throw new ResidentImportValidationException(currentPreview);
            }

            var liveUsers = await _context.Users.Where(user => user.Role == UserRole.Student).ToListAsync(ct);
            var liveByCode = liveUsers.ToDictionary(user => user.StudentCode, StringComparer.OrdinalIgnoreCase);
            var liveRooms = await _context.Rooms.Include(room => room.Building).ToListAsync(ct);
            var liveRoomByKey = liveRooms.ToDictionary(room => RoomKey(room.Building!.Code, room.RoomNumber), StringComparer.OrdinalIgnoreCase);
            var liveAssignments = await _context.RoomAssignments
                .Where(assignment => assignment.Status == RoomAssignmentStatus.Active)
                .ToListAsync(ct);
            var liveAssignmentByMssv = liveAssignments
                .GroupBy(assignment => assignment.StudentMssv, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var liveActiveUsersByRoom = BuildActiveUsersByRoom(liveUsers, liveAssignments);
            var validFileCodes = rows
                .Where(row => ResidentImportRowValidator.IsValidStudentCode(row.StudentCode))
                .Select(row => row.StudentCode.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var claimedUserIds = new HashSet<int>();
            var occupied = liveAssignments.GroupBy(assignment => assignment.RoomId)
                .ToDictionary(group => group.Key, group => group.Count());

            var isRosterSync = rows.Any(row => row.IsRoomRosterSync);
            var todayDate = DateOnly.FromDateTime(DateTime.UtcNow);
            var resolvedEntries = new List<(ResidentImportRow Row, Room Room)>(rows.Count);
            foreach (var row in rows)
            {
                if (!TryResolveRoom(liveRoomByKey, row.BuildingCode, row.RoomNumber, out var matchedRoom) || matchedRoom is null)
                {
                    throw new ResidentImportValidationException(await PreviewRowsAsync(rows, ct));
                }
                resolvedEntries.Add((row, matchedRoom));
            }

            // Phase 1: release active assignments for students moving rooms or no longer in a synced room roster.
            var releasedAnyAssignment = false;
            var fileTargetRoomByCode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var targetCodesByRoom = new Dictionary<int, HashSet<string>>();
            foreach (var (row, room) in resolvedEntries)
            {
                var studentCode = row.StudentCode.Trim();
                if (ResidentImportRowValidator.IsValidStudentCode(studentCode))
                {
                    fileTargetRoomByCode[studentCode] = room.Id;
                    if (!targetCodesByRoom.TryGetValue(room.Id, out var codeSet))
                    {
                        codeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        targetCodesByRoom[room.Id] = codeSet;
                    }
                    codeSet.Add(studentCode);
                }
            }

            if (isRosterSync)
            {
                var previewClaimedForSync = new HashSet<int>();
                foreach (var (row, room) in resolvedEntries)
                {
                    var studentCode = row.StudentCode.Trim();
                    if (!ResidentImportRowValidator.IsValidStudentCode(studentCode)) continue;
                    if (liveByCode.TryGetValue(studentCode, out var exactUser))
                    {
                        previewClaimedForSync.Add(exactUser.Id);
                    }
                    else
                    {
                        var candidate = FindSameRoomReplacementCandidate(
                            row, room.Id, liveActiveUsersByRoom, validFileCodes, previewClaimedForSync);
                        if (candidate is not null)
                        {
                            previewClaimedForSync.Add(candidate.Id);
                            targetCodesByRoom[room.Id].Add(candidate.StudentCode);
                        }
                    }
                }

                foreach (var assignment in liveAssignments.ToList())
                {
                    if (!targetCodesByRoom.TryGetValue(assignment.RoomId, out var keepCodes)) continue;
                    if (keepCodes.Contains(assignment.StudentMssv)) continue;

                    var staysInAnotherSyncedRoom = fileTargetRoomByCode.ContainsKey(assignment.StudentMssv);
                    assignment.Status = staysInAnotherSyncedRoom
                        ? RoomAssignmentStatus.Transferred
                        : RoomAssignmentStatus.CheckedOut;
                    assignment.EndDate = todayDate;
                    assignment.CheckoutInspectionNote = staysInAnotherSyncedRoom
                        ? "Chuyển phòng theo danh sách Excel đồng bộ"
                        : "Rời phòng theo danh sách Excel đồng bộ phòng";
                    _context.Update(assignment);
                    liveAssignmentByMssv.Remove(assignment.StudentMssv);
                    occupied[assignment.RoomId] = Math.Max(0, occupied.GetValueOrDefault(assignment.RoomId) - 1);

                    if (!staysInAnotherSyncedRoom && liveByCode.TryGetValue(assignment.StudentMssv, out var absentUser))
                    {
                        absentUser.RoomId = null;
                        absentUser.Status = UserStatus.CheckedOut;
                        absentUser.SecurityStamp = Guid.NewGuid().ToString("N");
                        _context.Update(absentUser);
                    }
                    releasedAnyAssignment = true;
                }
            }

            foreach (var (row, room) in resolvedEntries)
            {
                var studentCode = row.StudentCode.Trim();
                if (liveAssignmentByMssv.TryGetValue(studentCode, out var currentAssignment)
                    && currentAssignment.RoomId != room.Id)
                {
                    currentAssignment.Status = RoomAssignmentStatus.Transferred;
                    currentAssignment.EndDate = todayDate;
                    currentAssignment.CheckoutInspectionNote = $"Đồng bộ sang {room.Building?.Code}-{room.RoomNumber} qua import Excel";
                    _context.Update(currentAssignment);
                    liveAssignmentByMssv.Remove(studentCode);
                    occupied[currentAssignment.RoomId] = Math.Max(0, occupied.GetValueOrDefault(currentAssignment.RoomId) - 1);
                    releasedAnyAssignment = true;
                }
            }

            if (releasedAnyAssignment)
            {
                // Flush ended assignments first to release the filtered unique active-assignment index on StudentMssv.
                await _context.SaveChangesAsync(ct);
            }

            // Phase 2: update room metadata, upsert residents, and create/sync active assignments.
            foreach (var (row, room) in resolvedEntries)
            {
                var studentCode = row.StudentCode.Trim();
                var roomMetadataChanged = false;
                if (row.RoomCapacity is >= 1 and <= 8 && room.Capacity != row.RoomCapacity.Value)
                {
                    room.Capacity = row.RoomCapacity.Value;
                    roomMetadataChanged = true;
                }
                if (IsFullAmenityBuilding(room.Building?.Code))
                {
                    if (!room.HasAirConditioner || !room.HasWaterHeater)
                    {
                        room.HasAirConditioner = true;
                        room.HasWaterHeater = true;
                        roomMetadataChanged = true;
                    }
                }
                else if (row.HasAirConditioner.HasValue || row.HasWaterHeater.HasValue)
                {
                    if (row.HasAirConditioner.HasValue && room.HasAirConditioner != row.HasAirConditioner.Value)
                    {
                        room.HasAirConditioner = row.HasAirConditioner.Value;
                        roomMetadataChanged = true;
                    }
                    if (row.HasWaterHeater.HasValue && room.HasWaterHeater != row.HasWaterHeater.Value)
                    {
                        room.HasWaterHeater = row.HasWaterHeater.Value;
                        roomMetadataChanged = true;
                    }
                }
                if (roomMetadataChanged)
                {
                    _context.Update(room);
                }

                var existing = liveByCode.GetValueOrDefault(studentCode);
                if (existing is not null)
                {
                    claimedUserIds.Add(existing.Id);
                    ApplyProfile(existing, row);
                    if (existing.Status != UserStatus.Active)
                    {
                        existing.Status = UserStatus.Active;
                        existing.SecurityStamp = Guid.NewGuid().ToString("N");
                    }

                    if (!liveAssignmentByMssv.TryGetValue(existing.StudentCode, out var activeAssignment))
                    {
                        var roomOccupancy = occupied.GetValueOrDefault(room.Id);
                        if (roomOccupancy >= room.Capacity)
                        {
                            throw new ResidentImportValidationException(await PreviewRowsAsync(rows, ct));
                        }
                        var syncedAssignment = new RoomAssignment
                        {
                            StudentMssv = existing.StudentCode,
                            Student = existing,
                            RoomId = room.Id,
                            Room = room,
                            StartDate = ResidentImportRowValidator.ParseDate(row.StartDate) ?? todayDate,
                            EndDate = ResidentImportRowValidator.ParseDate(row.EndDate),
                            Status = RoomAssignmentStatus.Active
                        };
                        await _context.AddAsync(syncedAssignment, ct);
                        liveAssignmentByMssv[existing.StudentCode] = syncedAssignment;
                        occupied[room.Id] = roomOccupancy + 1;
                    }

                    existing.RoomId = room.Id;
                    _context.Update(existing);
                    updatedCount++;
                    continue;
                }

                User? supersededResident = null;
                if (ResidentImportRowValidator.IsValidStudentCode(studentCode))
                {
                    supersededResident = FindSameRoomReplacementCandidate(
                        row,
                        room.Id,
                        liveActiveUsersByRoom,
                        validFileCodes,
                        claimedUserIds);
                    if (supersededResident is not null)
                    {
                        claimedUserIds.Add(supersededResident.Id);
                        if (liveAssignmentByMssv.TryGetValue(supersededResident.StudentCode, out var oldAssignment))
                        {
                            oldAssignment.Status = RoomAssignmentStatus.Transferred;
                            oldAssignment.EndDate = todayDate;
                            oldAssignment.CheckoutInspectionNote = $"Cập nhật MSSV từ {supersededResident.StudentCode} sang {studentCode}";
                            _context.Update(oldAssignment);
                            liveAssignmentByMssv.Remove(supersededResident.StudentCode);
                            occupied[room.Id] = Math.Max(0, occupied.GetValueOrDefault(room.Id) - 1);
                        }
                        supersededResident.Status = UserStatus.CheckedOut;
                        supersededResident.RoomId = null;
                        supersededResident.SecurityStamp = Guid.NewGuid().ToString("N");
                        _context.Update(supersededResident);
                    }
                }

                var currentOccupancy = occupied.GetValueOrDefault(room.Id);
                if (currentOccupancy >= room.Capacity)
                {
                    throw new ResidentImportValidationException(await PreviewRowsAsync(rows, ct));
                }

                var credential = _credentialService.CreateInitialCredential();
                var student = new User
                {
                    StudentCode = studentCode,
                    FullName = row.FullName.Trim(),
                    PasswordHash = credential.PasswordHash,
                    Role = UserRole.Student,
                    Status = UserStatus.Active,
                    MustChangePassword = true,
                    SecurityStamp = Guid.NewGuid().ToString("N"),
                    Gender = ResidentImportRowValidator.ParseGender(row.Gender),
                    DateOfBirth = ResidentImportRowValidator.ParseDate(row.DateOfBirth),
                    Phone = row.Phone.Trim(),
                    Email = row.Email.Trim(),
                    Nationality = string.IsNullOrWhiteSpace(row.Nationality) ? supersededResident?.Nationality : row.Nationality.Trim(),
                    Cccd = string.IsNullOrWhiteSpace(row.Cccd) ? supersededResident?.Cccd : row.Cccd.Trim(),
                    Hometown = string.IsNullOrWhiteSpace(row.Hometown) ? supersededResident?.Hometown : row.Hometown.Trim(),
                    Ethnicity = string.IsNullOrWhiteSpace(row.Ethnicity) ? supersededResident?.Ethnicity : row.Ethnicity.Trim(),
                    ParentName = string.IsNullOrWhiteSpace(row.ParentName) ? supersededResident?.ParentName : row.ParentName.Trim(),
                    ParentPhone = string.IsNullOrWhiteSpace(row.ParentPhone) ? supersededResident?.ParentPhone : row.ParentPhone.Trim(),
                    RoomId = room.Id,
                    CreatedAt = DateTime.UtcNow
                };
                var startDate = ResidentImportRowValidator.ParseDate(row.StartDate) ?? todayDate;
                var assignment = new RoomAssignment
                {
                    StudentMssv = studentCode,
                    Student = student,
                    RoomId = room.Id,
                    Room = room,
                    StartDate = startDate,
                    EndDate = ResidentImportRowValidator.ParseDate(row.EndDate),
                    Status = RoomAssignmentStatus.Active
                };
                student.RoomAssignments.Add(assignment);
                await _context.AddAsync(student, ct);
                await _context.AddAsync(assignment, ct);
                liveAssignmentByMssv[studentCode] = assignment;
                occupied[room.Id] = currentOccupancy + 1;
                credentials.Add((student.Email!, student.StudentCode, credential.TemporaryPassword));
                liveByCode[studentCode] = student;
                if (supersededResident is not null)
                    updatedCount++;
                else
                    createdCount++;
            }

            foreach (var liveRoom in liveRooms)
            {
                var updatedOccupancy = occupied.GetValueOrDefault(liveRoom.Id);
                if (liveRoom.CurrentOccupancy != updatedOccupancy)
                {
                    liveRoom.CurrentOccupancy = updatedOccupancy;
                    _context.Update(liveRoom);
                }
            }

            var rejectedCount = rejectedReasons.Select(reason => reason.RowNumber).Distinct().Count();
            foreach (var buildingGroup in liveRooms.Where(r => r.Building is not null).GroupBy(r => r.Building!))
            {
                var updatedBuildingCapacity = buildingGroup.Sum(r => r.Capacity);
                if (buildingGroup.Key.Capacity != updatedBuildingCapacity)
                {
                    buildingGroup.Key.Capacity = updatedBuildingCapacity;
                    _context.Update(buildingGroup.Key);
                }
            }
            await _context.AddAsync(new ResidentImportAudit
            {
                ImportedBy = importedBy,
                ImportedAt = DateTime.UtcNow,
                TotalRows = rows.Count,
                AcceptedRows = rows.Count - rejectedCount,
                UpdatedRows = updatedCount,
                RejectedRows = rejectedCount,
                RejectedReasonsJson = JsonSerializer.Serialize(rejectedReasons)
            }, ct);
        }, cancellationToken);

        var sent = 0;
        var failed = new List<string>();
        if (_emailSender.IsConfigured)
        {
            foreach (var credential in credentials)
            {
                try
                {
                    await _emailSender.SendInitialCredentialAsync(
                        credential.Email,
                        credential.StudentCode,
                        credential.Password,
                        cancellationToken);
                    sent++;
                }
                catch
                {
                    failed.Add(credential.StudentCode);
                }
            }
        }

        return new ResidentImportCommitResult
        {
            CreatedRows = createdCount,
            UpdatedRows = updatedCount,
            CredentialEmailsSent = sent,
            FailedCredentialEmails = failed
        };
    }

    public async Task<IReadOnlyList<RoomMapDto>> GetRoomMapAsync(string? buildingCode, int? floor, CancellationToken cancellationToken = default)
    {
        var roomsQuery = _context.Rooms.Include(room => room.Building).AsQueryable();
        if (!string.IsNullOrWhiteSpace(buildingCode))
        {
            var normalizedCode = buildingCode.Trim().ToUpperInvariant();
            roomsQuery = roomsQuery.Where(room => room.Building != null && room.Building.Code == normalizedCode);
        }
        if (floor.HasValue) roomsQuery = roomsQuery.Where(room => room.Floor == floor.Value);

        var rooms = (await roomsQuery.ToListAsync(cancellationToken))
            .OrderBy(room => ExtractNumericSortKey(room.Building?.Code))
            .ThenBy(room => room.Building?.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(room => room.Floor)
            .ThenBy(room => ExtractNumericSortKey(room.RoomNumber))
            .ThenBy(room => room.RoomNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var activeAssignments = await _context.RoomAssignments
            .Where(assignment => assignment.Status == RoomAssignmentStatus.Active)
            .ToListAsync(cancellationToken);
        var residents = await _context.Users.Where(user => user.Role == UserRole.Student).ToListAsync(cancellationToken);
        var residentsByCode = residents.ToDictionary(user => user.StudentCode, StringComparer.OrdinalIgnoreCase);
        var assignmentsByRoom = activeAssignments.GroupBy(assignment => assignment.RoomId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        return rooms.Select(room =>
        {
            var assignments = assignmentsByRoom.GetValueOrDefault(room.Id) ?? [];
            var occupancy = assignments.Length;
            var status = room.ConfiguredStatus == RoomStatus.Maintenance
                ? RoomStatus.Maintenance
                : occupancy == 0
                    ? RoomStatus.Empty
                    : occupancy >= room.Capacity ? RoomStatus.Full : RoomStatus.Available;
            return new RoomMapDto
            {
                RoomId = room.Id,
                BuildingCode = room.Building?.Code ?? string.Empty,
                BuildingName = room.Building?.Name ?? string.Empty,
                RoomNumber = room.RoomNumber,
                Floor = room.Floor,
                Capacity = room.Capacity,
                CurrentOccupancy = occupancy,
                HasAirConditioner = room.HasAirConditioner || IsFullAmenityBuilding(room.Building?.Code),
                HasWaterHeater = room.HasWaterHeater || IsFullAmenityBuilding(room.Building?.Code),
                Status = status.ToString(),
                Residents = assignments
                    .Select(assignment => residentsByCode.GetValueOrDefault(assignment.StudentMssv))
                    .Where(student => student is not null)
                    .Select(student => new RoomResidentDto
                    {
                        StudentCode = student!.StudentCode,
                        FullName = student.FullName,
                        Gender = student.Gender?.ToString(),
                        DateOfBirth = student.DateOfBirth,
                        Hometown = student.Hometown,
                        Phone = student.Phone,
                        Email = student.Email,
                        Cccd = student.Cccd,
                        ParentName = student.ParentName,
                        ParentPhone = student.ParentPhone,
                        Nationality = student.Nationality
                    }).ToArray()
            };
        }).ToArray();
    }

    public async Task<IReadOnlyList<BuildingSummaryDto>> GetBuildingsAsync(CancellationToken cancellationToken = default)
    {
        var buildings = await _context.Buildings
            .Include(b => b.Rooms)
            .OrderBy(b => b.Code)
            .ToListAsync(cancellationToken);

        if (buildings.Count > 0)
            return buildings
                .OrderBy(b => ExtractNumericSortKey(b.Code))
                .ThenBy(b => b.Code, StringComparer.OrdinalIgnoreCase)
                .Select(b =>
                {
                    var isFullAmenities = IsFullAmenityBuilding(b.Code)
                        || (b.Rooms.Count > 0 && b.Rooms.All(r => r.HasAirConditioner && r.HasWaterHeater));
                    return new BuildingSummaryDto
                    {
                        Id = b.Id,
                        Code = b.Code,
                        Name = b.Name,
                        Area = b.Area.ToString(),
                        DesignatedGender = string.Empty,
                        TotalRooms = b.TotalRooms,
                        Capacity = b.Capacity,
                        HasFullAmenities = isFullAmenities,
                        DefaultAmenities = isFullAmenities ? "Full Điều hòa & Nóng lạnh (ĐHNL)" : string.Empty
                    };
                })
                .ToArray();

        return RequiredBuildingCodes.Select((code, idx) =>
        {
            var isFullAmenities = IsFullAmenityBuilding(code);
            return new BuildingSummaryDto
            {
                Id = idx + 1,
                Code = code,
                Name = $"Tòa {code}",
                Area = idx <= 5 ? "South" : "North",
                DesignatedGender = string.Empty,
                TotalRooms = 40,
                Capacity = 160,
                HasFullAmenities = isFullAmenities,
                DefaultAmenities = isFullAmenities ? "Full Điều hòa & Nóng lạnh (ĐHNL)" : string.Empty
            };
        }).ToArray();
    }

    public async Task<IReadOnlyList<ResidentSearchResultDto>> SearchResidentsAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<ResidentSearchResultDto>();

        var trimmed = query.Trim();

        var activeAssignments = await _context.RoomAssignments
            .Where(a => a.Status == RoomAssignmentStatus.Active)
            .Include(a => a.Room)
            .ThenInclude(r => r!.Building)
            .ToListAsync(cancellationToken);

        var assignmentsByMssv = activeAssignments
            .GroupBy(a => a.StudentMssv, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var students = await _context.Users
            .Where(u => u.Role == UserRole.Student && u.Status == UserStatus.Active)
            .ToListAsync(cancellationToken);

        var matching = students.Where(u =>
            u.StudentCode.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            u.FullName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(u.Phone) && u.Phone.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(u.Email) && u.Email.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(u.Cccd) && u.Cccd.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(u.Hometown) && u.Hometown.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
            (assignmentsByMssv.TryGetValue(u.StudentCode, out var assign) &&
                ((assign.Room != null && (
                    assign.Room.RoomNumber.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    $"{assign.Room.Building?.Code}-{assign.Room.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    $"{assign.Room.Building?.Code} {assign.Room.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    $"P{assign.Room.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    $"P.{assign.Room.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                )) ||
                 (assign.Room?.Building != null && assign.Room.Building.Code.Contains(trimmed, StringComparison.OrdinalIgnoreCase))))
        ).Take(50).ToList();

        var studentResults = matching.Select(u =>
        {
            assignmentsByMssv.TryGetValue(u.StudentCode, out var assign);
            var room = assign?.Room;
            return new ResidentSearchResultDto
            {
                StudentCode = u.StudentCode,
                FullName = u.FullName,
                Gender = u.Gender?.ToString(),
                DateOfBirth = u.DateOfBirth,
                Phone = u.Phone,
                Email = u.Email,
                Hometown = u.Hometown,
                Cccd = u.Cccd,
                ParentName = u.ParentName,
                ParentPhone = u.ParentPhone,
                Nationality = u.Nationality,
                Status = u.Status.ToString(),
                RoomId = room?.Id,
                RoomNumber = room?.RoomNumber,
                Floor = room?.Floor,
                BuildingCode = room?.Building?.Code,
                BuildingName = room?.Building?.Name
            };
        }).ToList();

        // Also check if query matches any room directly
        var allRooms = await _context.Rooms
            .Include(r => r.Building)
            .ToListAsync(cancellationToken);

        var matchingRooms = allRooms.Where(r =>
            r.RoomNumber.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            r.RoomNumber.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            (r.Building != null && (
                $"{r.Building.Code}-{r.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                $"{r.Building.Code} {r.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                $"P{r.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                $"P.{r.RoomNumber}".Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                r.Building.Code.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
            ))
        ).ToList();

        var includedRoomIds = studentResults.Where(s => s.RoomId.HasValue).Select(s => s.RoomId!.Value).ToHashSet();
        foreach (var r in matchingRooms)
        {
            if (!includedRoomIds.Contains(r.Id))
            {
                var isOccupied = activeAssignments.Any(a => a.RoomId == r.Id);
                var roomLabel = r.RoomNumber.StartsWith("P", StringComparison.OrdinalIgnoreCase)
                    || r.RoomNumber.StartsWith("TH", StringComparison.OrdinalIgnoreCase)
                    ? r.RoomNumber
                    : $"P.{r.RoomNumber}";
                studentResults.Add(new ResidentSearchResultDto
                {
                    StudentCode = string.Empty,
                    FullName = isOccupied ? $"(Phòng {roomLabel})" : $"(Phòng {roomLabel} - {(r.ConfiguredStatus == RoomStatus.Maintenance ? "bảo trì" : "trống")})",
                    Gender = null,
                    DateOfBirth = null,
                    Phone = null,
                    Email = null,
                    Hometown = null,
                    Cccd = null,
                    ParentName = null,
                    ParentPhone = null,
                    Nationality = null,
                    Status = r.ConfiguredStatus == RoomStatus.Maintenance ? "Maintenance" : isOccupied ? "Occupied" : "Empty",
                    RoomId = r.Id,
                    RoomNumber = r.RoomNumber,
                    Floor = r.Floor,
                    BuildingCode = r.Building?.Code,
                    BuildingName = r.Building?.Name
                });
            }
        }

        return studentResults.Take(50).ToArray();
    }

    public static byte[] GenerateSampleWorkbook()
    {
        const string spreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var memory = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(archive, "xl/workbook.xml",
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Residents\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            WriteZipEntry(archive, "xl/_rels/workbook.xml.rels",
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\"/></Relationships>");

            var headers = new[] { "Mã SV", "Họ và tên", "Giới tính", "Ngày sinh", "Số điện thoại", "Tòa nhà", "Số phòng", "Ngày kết thúc" };
            var sampleRow1 = new[] { "20260101", "Nguyễn Văn An", "Nam", "2004-05-17", "+84912345671", "A1", "101", "" };
            var sampleRow2 = new[] { "20260102", "Trần Thị Mai", "Nữ", "2004-08-12", "+84912345672", "A2", "101", "" };
            var sampleRow3 = new[] { "20260103", "Lê Hoàng Nam", "Nam", "2004-11-25", "+84912345673", "A1", "102", "" };

            var ns = System.Xml.Linq.XNamespace.Get(spreadsheetNs);
            var sheetData = new System.Xml.Linq.XElement(ns + "sheetData");
            sheetData.Add(CreateExcelRow(ns, 1, headers));
            sheetData.Add(CreateExcelRow(ns, 2, sampleRow1));
            sheetData.Add(CreateExcelRow(ns, 3, sampleRow2));
            sheetData.Add(CreateExcelRow(ns, 4, sampleRow3));
            var document = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement(ns + "worksheet", sheetData));
            WriteZipEntry(archive, "xl/worksheets/sheet1.xml", document.ToString(System.Xml.Linq.SaveOptions.DisableFormatting));
        }
        return memory.ToArray();
    }

    private static System.Xml.Linq.XElement CreateExcelRow(System.Xml.Linq.XNamespace ns, int rowNumber, IReadOnlyList<string> cells)
    {
        var row = new System.Xml.Linq.XElement(ns + "row", new System.Xml.Linq.XAttribute("r", rowNumber));
        for (var i = 0; i < cells.Count; i++)
        {
            if (string.IsNullOrEmpty(cells[i])) continue;
            var colName = GetExcelColumnName(i + 1);
            row.Add(new System.Xml.Linq.XElement(ns + "c",
                new System.Xml.Linq.XAttribute("r", $"{colName}{rowNumber}"),
                new System.Xml.Linq.XAttribute("t", "inlineStr"),
                new System.Xml.Linq.XElement(ns + "is", new System.Xml.Linq.XElement(ns + "t", cells[i]))));
        }
        return row;
    }

    private static string GetExcelColumnName(int index)
    {
        var sb = new System.Text.StringBuilder();
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return sb.ToString();
    }

    private static void WriteZipEntry(System.IO.Compression.ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), System.Text.Encoding.UTF8);
        writer.Write(content);
    }

    public async Task<ResidentProfileDto?> GetResidentAsync(string studentCode, CancellationToken cancellationToken = default)
    {
        var code = studentCode.Trim();
        var student = await _context.Users
            .Where(user => user.Role == UserRole.Student && user.StudentCode.ToLower() == code.ToLower())
            .Select(user => new
            {
                user.StudentCode,
                user.FullName,
                user.Gender,
                user.DateOfBirth,
                user.Phone,
                user.Email,
                user.Nationality,
                user.Cccd,
                user.Hometown,
                user.Ethnicity,
                user.ParentName,
                user.ParentPhone,
                user.Status,
                RoomId = user.RoomAssignments
                    .Where(item => item.Status == RoomAssignmentStatus.Active)
                    .Select(item => (int?)item.RoomId)
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (student is null) return null;

        var room = student.RoomId is int roomId
            ? await _context.Rooms.Include(item => item.Building).FirstOrDefaultAsync(item => item.Id == roomId, cancellationToken)
            : null;
        return new ResidentProfileDto
        {
            StudentCode = student.StudentCode,
            FullName = student.FullName,
            Gender = student.Gender,
            DateOfBirth = student.DateOfBirth,
            Phone = student.Phone,
            Email = student.Email,
            Nationality = student.Nationality,
            Cccd = student.Cccd,
            Hometown = student.Hometown,
            Ethnicity = student.Ethnicity,
            ParentName = student.ParentName,
            ParentPhone = student.ParentPhone,
            Status = student.Status,
            RoomId = room?.Id,
            RoomNumber = room?.RoomNumber,
            Floor = room?.Floor,
            BuildingCode = room?.Building?.Code,
            BuildingName = room?.Building?.Name
        };
    }

    public async Task TransferAsync(string studentCode, int targetRoomId, string? reason, CancellationToken cancellationToken = default)
    {
        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var code = studentCode.Trim();
            var student = await _context.Users.FirstOrDefaultAsync(user => user.StudentCode == code && user.Role == UserRole.Student, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy sinh viên.");
            if (student.Status != UserStatus.Active) throw new InvalidOperationException("Tài khoản sinh viên không ở trạng thái Active.");

            var current = await _context.RoomAssignments.FirstOrDefaultAsync(
                assignment => assignment.StudentMssv == code && assignment.Status == RoomAssignmentStatus.Active, ct)
                ?? throw new InvalidOperationException("Sinh viên chưa có phân công phòng đang hiệu lực.");
            if (current.RoomId == targetRoomId) throw new InvalidOperationException("Sinh viên đang ở phòng đích.");

            var target = await _context.Rooms.Include(room => room.Building).FirstOrDefaultAsync(room => room.Id == targetRoomId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy phòng đích.");
            if (target.ConfiguredStatus == RoomStatus.Maintenance)
                throw new InvalidOperationException("Phòng đích đang được bảo trì.");

            var occupancy = await _context.RoomAssignments.CountAsync(
                assignment => assignment.RoomId == targetRoomId && assignment.Status == RoomAssignmentStatus.Active, ct);
            if (occupancy >= target.Capacity)
                throw new RoomCapacityExceededException("Phòng đích đã đủ sức chứa.");

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            current.Status = RoomAssignmentStatus.Transferred;
            current.EndDate = today;
            _context.Update(current);
            var currentRoom = await _context.Rooms.FirstOrDefaultAsync(room => room.Id == current.RoomId, ct);
            if (currentRoom is not null)
            {
                var remainingOccupancy = await _context.RoomAssignments.CountAsync(
                    assignment => assignment.RoomId == current.RoomId && assignment.Status == RoomAssignmentStatus.Active, ct) - 1;
                currentRoom.CurrentOccupancy = Math.Max(0, remainingOccupancy);
                _context.Update(currentRoom);
            }
            target.CurrentOccupancy = occupancy + 1;
            _context.Update(target);
            // Release the filtered unique active-assignment index before inserting its replacement row.
            // The surrounding serializable transaction keeps this intermediate state invisible to other requests.
            await _context.SaveChangesAsync(ct);
            await _context.AddAsync(new RoomAssignment
            {
                StudentMssv = student.StudentCode,
                RoomId = targetRoomId,
                StartDate = today,
                Status = RoomAssignmentStatus.Active
            }, ct);
            student.RoomId = targetRoomId;
            _context.Update(student);
        }, cancellationToken);
    }

    public async Task CheckoutAsync(string studentCode, DateOnly checkoutDate, string? inspectionNote, int actorId, CancellationToken cancellationToken = default)
    {
        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var code = studentCode.Trim();
            var student = await _context.Users.FirstOrDefaultAsync(user => user.StudentCode == code && user.Role == UserRole.Student, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy sinh viên.");
            var assignment = await _context.RoomAssignments.FirstOrDefaultAsync(
                item => item.StudentMssv == code && item.Status == RoomAssignmentStatus.Active, ct)
                ?? throw new InvalidOperationException("Sinh viên không có phân công phòng đang hiệu lực.");

            assignment.Status = RoomAssignmentStatus.CheckedOut;
            assignment.EndDate = checkoutDate;
            assignment.CheckoutInspectionNote = inspectionNote?.Trim();
            student.Status = UserStatus.CheckedOut;
            student.RoomId = null;
            student.SecurityStamp = Guid.NewGuid().ToString("N");
            _context.Update(assignment);
            _context.Update(student);
            var room = await _context.Rooms.FirstOrDefaultAsync(item => item.Id == assignment.RoomId, ct);
            if (room is not null)
            {
                var remaining = await _context.RoomAssignments.CountAsync(item => item.RoomId == room.Id && item.Status == RoomAssignmentStatus.Active, ct) - 1;
                room.CurrentOccupancy = Math.Max(0, remaining);
                _context.Update(room);
            }

            var activeContracts = await _context.ParkingContracts
                .Where(contract => contract.StudentMssv == code && (contract.Status == "Active" || contract.Status == "Expired"))
                .ToListAsync(ct);
            var activeContractIds = activeContracts.Select(c => c.Id).ToList();
            foreach (var contract in activeContracts)
            {
                contract.Status = "CheckoutPendingRefund";
                _context.Update(contract);
            }

            if (activeContractIds.Count > 0)
            {
                var pendingRenewals = await _context.ParkingRenewalRequests
                    .Where(r => activeContractIds.Contains(r.ParkingContractId) && r.Status == ParkingRenewalStatus.PendingPayment)
                    .ToListAsync(ct);
                foreach (var renewal in pendingRenewals)
                {
                    renewal.Status = ParkingRenewalStatus.Cancelled;
                    _context.Update(renewal);
                }
            }

        }, cancellationToken);
    }

    public async Task RecordCardChipReturnAsync(int contractId, bool returned, string? note, int actorId, CancellationToken cancellationToken = default)
    {
        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var contract = await _context.ParkingContracts.FirstOrDefaultAsync(item => item.Id == contractId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hợp đồng gửi xe.");
            if (contract.Status != "CheckoutPendingRefund")
                throw new InvalidOperationException("Chỉ hợp đồng đang chờ hoàn cọc mới được đối soát thẻ/chip.");
            if (contract.RefundedAt.HasValue || contract.CardChipReturned == true)
                throw new InvalidOperationException("Thẻ/chip đã được đối soát, hoặc hợp đồng đã hoàn tiền.");

            contract.CardChipReturned = returned;
            contract.CardChipReturnedAt = DateTime.UtcNow;
            contract.CardChipReturnedBy = actorId;
            contract.CardChipReturnNote = note?.Trim();
            _context.Update(contract);
        }, cancellationToken);
    }

    public async Task RecordCashRefundAsync(int contractId, decimal amount, string? note, int actorId, CancellationToken cancellationToken = default)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount), "Số tiền hoàn phải lớn hơn 0.");
        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            var contract = await _context.ParkingContracts.FirstOrDefaultAsync(item => item.Id == contractId, ct)
                ?? throw new KeyNotFoundException("Không tìm thấy hợp đồng gửi xe.");
            if (contract.Status != "CheckoutPendingRefund")
                throw new InvalidOperationException("Hợp đồng chưa ở trạng thái chờ hoàn cọc.");
            if (contract.CardChipReturned != true || !contract.CardChipReturnedAt.HasValue)
                throw new InvalidOperationException("Cần đối soát thẻ/chip đã được trả trước khi ghi nhận hoàn tiền mặt.");
            if (contract.RefundedAt.HasValue)
                throw new InvalidOperationException("Hợp đồng này đã ghi nhận hoàn tiền.");

            var nowUtc = DateTime.UtcNow;
            contract.RefundAmount = amount;
            contract.RefundedAt = nowUtc;
            contract.RefundedBy = actorId;
            contract.RefundNote = note?.Trim();
            contract.Status = "Refunded";
            _context.Update(contract);

            await _context.AddAsync(new ParkingRefund
            {
                ParkingContractId = contract.Id,
                Amount = amount,
                CardReturnedAt = contract.CardChipReturnedAt!.Value,
                RefundedAt = nowUtc,
                RefundedBy = actorId,
                CardReturnNote = contract.CardChipReturnNote,
                RefundNote = contract.RefundNote
            }, ct);
        }, cancellationToken);
    }

    private async Task<ResidentImportPreviewDto> PreviewRowsAsync(IReadOnlyList<ResidentImportRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0) throw new InvalidOperationException("Tệp không có dòng dữ liệu.");
        if (rows.Count > MaximumImportRows) throw new InvalidOperationException("Mỗi lần import tối đa 1.200 dòng sinh viên.");

        var buildings = await _context.Buildings.Include(building => building.Rooms).ToListAsync(cancellationToken);
        var rooms = await _context.Rooms.Include(room => room.Building).ToListAsync(cancellationToken);
        var users = await _context.Users.Where(user => user.Role == UserRole.Student).ToListAsync(cancellationToken);
        var assignments = await _context.RoomAssignments
            .Where(assignment => assignment.Status == RoomAssignmentStatus.Active)
            .ToListAsync(cancellationToken);
        var buildingByCode = buildings.ToDictionary(building => building.Code, StringComparer.OrdinalIgnoreCase);
        var roomByKey = rooms.ToDictionary(room => RoomKey(room.Building!.Code, room.RoomNumber), StringComparer.OrdinalIgnoreCase);
        var usersByCode = users.ToDictionary(user => user.StudentCode, StringComparer.OrdinalIgnoreCase);
        var activeUsersByRoom = BuildActiveUsersByRoom(users, assignments);
        var validFileCodes = rows
            .Where(row => ResidentImportRowValidator.IsValidStudentCode(row.StudentCode))
            .Select(row => row.StudentCode.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claimedUserIds = new HashSet<int>();
        var activeAssignmentByMssv = assignments
            .GroupBy(assignment => assignment.StudentMssv, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var occupied = assignments.GroupBy(assignment => assignment.RoomId).ToDictionary(group => group.Key, group => group.Count());
        var isRosterSync = rows.Any(row => row.IsRoomRosterSync);
        var duplicateCodes = rows.Where(row => ResidentImportRowValidator.IsValidStudentCode(row.StudentCode))
            .GroupBy(row => row.StudentCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannedByRoom = new Dictionary<int, int>();
        var seenFileRowsByRoom = new Dictionary<int, int>();
        var errors = new List<ResidentImportIssueDto>();
        var accepted = 0;
        var updated = 0;
        var topologyApproved = buildings.Count == RequiredBuildingCodes.Length
            && RequiredBuildingCodes.All(code => buildingByCode.TryGetValue(code, out var building)
            && building.TotalRooms > 0
            && building.Rooms.Count > 0
            && building.Rooms.Count == building.TotalRooms
            && building.Rooms.All(room => room.Capacity is >= 1 and <= 8));

        if (!topologyApproved)
        {
            errors.Add(new ResidentImportIssueDto
            {
                RowNumber = 0,
                ErrorCode = "RESIDENCY_TOPOLOGY_NOT_APPROVED",
                Message = "Import đang khóa cho tới khi danh mục phòng A1-A11 được Quản sinh xác nhận đầy đủ."
            });
        }

        foreach (var row in rows)
        {
            var rowErrors = _rowValidator.Validate(row).ToList();
            var code = row.StudentCode.Trim();
            if (duplicateCodes.Contains(code)) rowErrors.Add(("DUPLICATE_MSSV_IN_FILE", "MSSV xuất hiện nhiều hơn một lần trong tệp."));
            var gender = ResidentImportRowValidator.ParseGender(row.Gender);

            var buildingCode = row.BuildingCode.Trim().ToUpperInvariant();
            var roomNumber = ResidentImportRowValidator.NormalizeRoomNumber(row.RoomNumber);
            if (!buildingByCode.TryGetValue(buildingCode, out var building))
            {
                rowErrors.Add(("UNKNOWN_BUILDING", $"Không tìm thấy tòa {buildingCode}."));
            }

            var matchedExistingResident = false;
            if (!TryResolveRoom(roomByKey, buildingCode, roomNumber, out var room) || room is null)
            {
                rowErrors.Add(("UNKNOWN_ROOM", $"Không tìm thấy phòng {buildingCode}-{roomNumber}."));
                matchedExistingResident = ResidentImportRowValidator.IsValidStudentCode(code) && usersByCode.ContainsKey(code);
            }
            else
            {
                var effectiveCapacity = row.RoomCapacity is >= 1 and <= 8 ? row.RoomCapacity.Value : room.Capacity;
                if (effectiveCapacity is < 1 or > 8) rowErrors.Add(("INVALID_ROOM_CAPACITY", "Sức chứa phòng phải từ 1 đến 8."));
                var seenInRoom = seenFileRowsByRoom.GetValueOrDefault(room.Id) + 1;
                seenFileRowsByRoom[room.Id] = seenInRoom;

                var hasValidCode = ResidentImportRowValidator.IsValidStudentCode(code);
                User? existingResident = null;
                if (hasValidCode)
                {
                    if (usersByCode.TryGetValue(code, out existingResident))
                    {
                        claimedUserIds.Add(existingResident.Id);
                    }
                    else
                    {
                        existingResident = FindSameRoomReplacementCandidate(
                            row,
                            room.Id,
                            activeUsersByRoom,
                            validFileCodes,
                            claimedUserIds);
                        if (existingResident is not null)
                        {
                            claimedUserIds.Add(existingResident.Id);
                        }
                    }
                }

                matchedExistingResident = existingResident is not null;
                if (isRosterSync || !hasValidCode)
                {
                    if (seenInRoom > effectiveCapacity || seenInRoom > 8)
                        rowErrors.Add(("ROOM_CAPACITY_EXCEEDED", $"Phòng {buildingCode}-{roomNumber} vượt sức chứa tối đa {effectiveCapacity} sinh viên."));
                }
                else
                {
                    var alreadyActiveInTargetRoom = existingResident is not null
                        && existingResident.Status == UserStatus.Active
                        && activeAssignmentByMssv.TryGetValue(existingResident.StudentCode, out var activeAssignment)
                        && activeAssignment.RoomId == room.Id;
                    if (!alreadyActiveInTargetRoom)
                    {
                        var nextOccupancy = occupied.GetValueOrDefault(room.Id) + plannedByRoom.GetValueOrDefault(room.Id) + 1;
                        if (nextOccupancy > effectiveCapacity || nextOccupancy > 8)
                            rowErrors.Add(("ROOM_CAPACITY_EXCEEDED", $"Phòng {buildingCode}-{roomNumber} vượt sức chứa tối đa {effectiveCapacity} sinh viên."));
                        else
                            plannedByRoom[room.Id] = plannedByRoom.GetValueOrDefault(room.Id) + 1;
                    }
                }
            }

            foreach (var issue in rowErrors)
                errors.Add(new ResidentImportIssueDto { RowNumber = row.RowNumber, StudentCode = code, ErrorCode = issue.Code, Message = issue.Message });

            if (rowErrors.Count == 0)
            {
                accepted++;
                if (matchedExistingResident) updated++;
            }
        }

        return new ResidentImportPreviewDto
        {
            TotalRows = rows.Count,
            AcceptedRows = accepted,
            UpdatedRows = updated,
            RejectedRows = errors.Where(error => error.RowNumber > 0).Select(error => error.RowNumber).Distinct().Count(),
            TopologyApproved = topologyApproved,
            BlockingReason = !topologyApproved
                ? "Danh mục phòng A1-A11 chưa được duyệt."
                : errors.Count > 0
                    ? "Batch còn lỗi nghiêm trọng; cần sửa toàn bộ dòng lỗi trước khi xác nhận."
                    : null,
            CanCommit = topologyApproved && errors.Count == 0,
            Errors = errors
        };
    }

    private static void ApplyProfile(User user, ResidentImportRow row)
    {
        user.FullName = row.FullName.Trim();
        user.Gender = ResidentImportRowValidator.ParseGender(row.Gender);
        user.DateOfBirth = ResidentImportRowValidator.ParseDate(row.DateOfBirth);
        user.Phone = row.Phone.Trim();
        user.Email = row.Email.Trim();
        if (!string.IsNullOrWhiteSpace(row.Nationality)) user.Nationality = row.Nationality.Trim();
        if (!string.IsNullOrWhiteSpace(row.Cccd)) user.Cccd = row.Cccd.Trim();
        if (!string.IsNullOrWhiteSpace(row.Hometown)) user.Hometown = row.Hometown.Trim();
        if (!string.IsNullOrWhiteSpace(row.Ethnicity)) user.Ethnicity = row.Ethnicity.Trim();
        if (!string.IsNullOrWhiteSpace(row.ParentName)) user.ParentName = row.ParentName.Trim();
        if (!string.IsNullOrWhiteSpace(row.ParentPhone)) user.ParentPhone = row.ParentPhone.Trim();
    }

    private async Task RecordRejectedImportAsync(
        IReadOnlyList<ResidentImportRow> rows,
        int importedBy,
        ResidentImportPreviewDto preview,
        CancellationToken cancellationToken)
    {
        var rejectedRows = preview.Errors.Where(error => error.RowNumber > 0)
            .Select(error => error.RowNumber).Distinct().Count();
        await _context.ExecuteSerializableTransactionAsync(async ct =>
        {
            await _context.AddAsync(new ResidentImportAudit
            {
                ImportedBy = importedBy,
                ImportedAt = DateTime.UtcNow,
                TotalRows = rows.Count,
                AcceptedRows = preview.AcceptedRows,
                UpdatedRows = preview.UpdatedRows,
                RejectedRows = rejectedRows,
                RejectedReasonsJson = JsonSerializer.Serialize(preview.Errors)
            }, ct);
        }, cancellationToken);
    }

    private static Dictionary<int, List<User>> BuildActiveUsersByRoom(
        IReadOnlyList<User> users,
        IReadOnlyList<RoomAssignment> activeAssignments)
    {
        var userByCode = users.ToDictionary(u => u.StudentCode, StringComparer.OrdinalIgnoreCase);
        var byRoom = new Dictionary<int, List<User>>();
        foreach (var assignment in activeAssignments)
        {
            if (!userByCode.TryGetValue(assignment.StudentMssv, out var user)) continue;
            if (user.Status != UserStatus.Active) continue;
            if (!byRoom.TryGetValue(assignment.RoomId, out var list))
            {
                list = [];
                byRoom[assignment.RoomId] = list;
            }
            list.Add(user);
        }
        return byRoom;
    }

    private static User? FindSameRoomReplacementCandidate(
        ResidentImportRow row,
        int roomId,
        IReadOnlyDictionary<int, List<User>> activeUsersByRoom,
        HashSet<string> validFileCodes,
        HashSet<int> claimedUserIds)
    {
        if (!activeUsersByRoom.TryGetValue(roomId, out var roomUsers) || roomUsers.Count == 0)
            return null;

        var unclaimed = roomUsers
            .Where(user => !claimedUserIds.Contains(user.Id) && !validFileCodes.Contains(user.StudentCode))
            .ToList();
        if (unclaimed.Count == 0)
            return null;

        var normalizedCode = NormalizeCompactCode(row.StudentCode);
        if (!string.IsNullOrEmpty(normalizedCode))
        {
            var byNormalizedCode = unclaimed
                .Where(user => string.Equals(NormalizeCompactCode(user.StudentCode), normalizedCode, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (byNormalizedCode.Count == 1)
                return byNormalizedCode[0];
        }

        var normalizedName = NormalizePersonName(row.FullName);
        if (!string.IsNullOrEmpty(normalizedName))
        {
            var byName = unclaimed
                .Where(user => string.Equals(NormalizePersonName(user.FullName), normalizedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (byName.Count == 1)
                return byName[0];
        }

        return null;
    }

    private static string NormalizeCompactCode(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value, @"[^A-Za-z0-9]", string.Empty, RegexOptions.CultureInvariant);

    private static string NormalizePersonName(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.Trim(), @"\s+", " ", RegexOptions.CultureInvariant);

    private static bool IsFullAmenityBuilding(string? buildingCode)
        => string.Equals(buildingCode?.Trim(), "A1", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRoomNumber(string value) => ResidentImportRowValidator.NormalizeRoomNumber(value);
    private static string RoomKey(string buildingCode, string roomNumber) => $"{buildingCode.Trim().ToUpperInvariant()}|{NormalizeRoomNumber(roomNumber)}";

    private static bool TryResolveRoom(
        IReadOnlyDictionary<string, Room> roomByKey,
        string buildingCode,
        string rawRoomNumber,
        out Room? room)
    {
        var bCode = buildingCode.Trim().ToUpperInvariant();
        var normalized = NormalizeRoomNumber(rawRoomNumber);
        if (roomByKey.TryGetValue($"{bCode}|{normalized}", out room))
            return true;

        if (string.IsNullOrWhiteSpace(bCode) || string.IsNullOrWhiteSpace(normalized))
        {
            room = null;
            return false;
        }

        var ascii = RemoveDiacritics(normalized).ToUpperInvariant();
        ascii = Regex.Replace(ascii, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
        var withoutBuildingPrefix = Regex.Replace(ascii, $@"^{Regex.Escape(bCode)}\s*[-_.\s]\s*", string.Empty, RegexOptions.CultureInvariant);
        var withoutBuildingSuffix = Regex.Replace(withoutBuildingPrefix, $@"\s+{Regex.Escape(bCode)}$", string.Empty, RegexOptions.CultureInvariant);
        var compact = withoutBuildingPrefix.Replace(" ", string.Empty, StringComparison.Ordinal);

        var candidates = new List<string>
        {
            ascii,
            withoutBuildingPrefix,
            NormalizeRoomNumber(withoutBuildingPrefix),
            withoutBuildingSuffix,
            NormalizeRoomNumber(withoutBuildingSuffix),
            compact
        };

        if (withoutBuildingSuffix is "TH NHO" or "TH BE")
        {
            candidates.Add("TH BE");
            candidates.Add("TH");
        }

        if (compact.StartsWith("TH", StringComparison.OrdinalIgnoreCase)
            && !compact.EndsWith(bCode, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add($"{compact}{bCode}");
        }

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (roomByKey.TryGetValue($"{bCode}|{candidate}", out room))
                return true;
        }

        room = null;
        return false;
    }

    private static string RemoveDiacritics(string value)
    {
        var decomposed = value.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                builder.Append(ch);
        }
        return builder.ToString();
    }

    private static int ExtractNumericSortKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return int.MaxValue;
        var start = -1;
        var end = -1;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsDigit(value[i]))
            {
                if (start == -1) start = i;
                end = i;
            }
            else if (start != -1)
            {
                break;
            }
        }
        return start != -1 && int.TryParse(value.AsSpan(start, end - start + 1), out var number)
            ? number
            : int.MaxValue;
    }

}

public sealed class ResidentImportValidationException(ResidentImportPreviewDto preview)
    : InvalidOperationException("Tệp có lỗi; import được hủy hoàn toàn.")
{
    public ResidentImportPreviewDto Preview { get; } = preview;
}
