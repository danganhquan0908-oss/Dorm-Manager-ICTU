using Microsoft.EntityFrameworkCore;

namespace DormFix.Infrastructure.Data;

/// <summary>Maps the existing SQLite student database without applying application migrations to it.</summary>
public sealed class StudentAccountsDbContext(DbContextOptions<StudentAccountsDbContext> options) : DbContext(options)
{
    public DbSet<StudentAccountRow> StudentAccounts => Set<StudentAccountRow>();
    public DbSet<StudentRoomAssignmentRow> RoomAssignments => Set<StudentRoomAssignmentRow>();
    public DbSet<StudentRoomRow> Rooms => Set<StudentRoomRow>();
    public DbSet<StudentBuildingRow> Buildings => Set<StudentBuildingRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StudentAccountRow>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("Id");
            entity.Property(row => row.StudentCode).HasColumnName("StudentCode");
            entity.Property(row => row.FullName).HasColumnName("FullName");
            entity.Property(row => row.PasswordHash).HasColumnName("PasswordHash");
            entity.Property(row => row.Email).HasColumnName("Email");
            entity.Property(row => row.Role).HasColumnName("Role");
            entity.Property(row => row.Status).HasColumnName("Status");
            entity.Property(row => row.MustChangePassword).HasColumnName("MustChangePassword");
            entity.Property(row => row.SecurityStamp).HasColumnName("SecurityStamp");
            entity.Property(row => row.Gender).HasColumnName("Gender");
            entity.Property(row => row.DateOfBirth).HasColumnName("DateOfBirth");
            entity.Property(row => row.Phone).HasColumnName("Phone");
            entity.Property(row => row.Nationality).HasColumnName("Nationality");
            entity.Property(row => row.Cccd).HasColumnName("Cccd");
            entity.Property(row => row.Hometown).HasColumnName("Hometown");
            entity.Property(row => row.Ethnicity).HasColumnName("Ethnicity");
            entity.Property(row => row.ParentName).HasColumnName("ParentName");
            entity.Property(row => row.ParentPhone).HasColumnName("ParentPhone");
            entity.Property(row => row.RoomId).HasColumnName("RoomId");
            entity.Property(row => row.CreatedAt).HasColumnName("CreatedAt");
        });

        modelBuilder.Entity<StudentRoomAssignmentRow>(entity =>
        {
            entity.ToTable("room_assignments");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("Id");
            entity.Property(row => row.StudentCode).HasColumnName("StudentMssv");
            entity.Property(row => row.RoomId).HasColumnName("RoomId");
            entity.Property(row => row.StartDate).HasColumnName("StartDate");
            entity.Property(row => row.EndDate).HasColumnName("EndDate");
            entity.Property(row => row.Status).HasColumnName("Status");
        });

        modelBuilder.Entity<StudentRoomRow>(entity =>
        {
            entity.ToTable("rooms");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("Id");
            entity.Property(row => row.BuildingId).HasColumnName("BuildingId");
            entity.Property(row => row.RoomNumber).HasColumnName("RoomNumber");
            entity.Property(row => row.Floor).HasColumnName("Floor");
            entity.Property(row => row.Capacity).HasColumnName("Capacity");
            entity.Property(row => row.CurrentOccupancy).HasColumnName("CurrentOccupancy");
            entity.Property(row => row.Status).HasColumnName("ConfiguredStatus");
        });

        modelBuilder.Entity<StudentBuildingRow>(entity =>
        {
            entity.ToTable("buildings");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("Id");
            entity.Property(row => row.Code).HasColumnName("Code");
            entity.Property(row => row.Name).HasColumnName("Name");
            entity.Property(row => row.Area).HasColumnName("Area");
            entity.Property(row => row.DesignatedGender).HasColumnName("DesignatedGender");
            entity.Property(row => row.TotalRooms).HasColumnName("TotalRooms");
            entity.Property(row => row.Capacity).HasColumnName("Capacity");
        });
    }
}

public sealed class StudentAccountRow
{
    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public int Role { get; set; }
    public int Status { get; set; }
    public bool MustChangePassword { get; set; }
    public string SecurityStamp { get; set; } = string.Empty;
    public int? Gender { get; set; }
    public string? DateOfBirth { get; set; }
    public string? Phone { get; set; }
    public string? Cccd { get; set; }
    public string? Hometown { get; set; }
    public string? Ethnicity { get; set; }
    public string? ParentName { get; set; }
    public string? ParentPhone { get; set; }
    public string? Nationality { get; set; }
    public int? RoomId { get; set; }
    public string? CreatedAt { get; set; }
}

public sealed class StudentRoomAssignmentRow
{
    public string Id { get; set; } = string.Empty;
    public string StudentCode { get; set; } = string.Empty;
    public int RoomId { get; set; }
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public int Status { get; set; }
}

public sealed class StudentRoomRow
{
    public int Id { get; set; }
    public int BuildingId { get; set; }
    public string RoomNumber { get; set; } = string.Empty;
    public int Floor { get; set; }
    public int Capacity { get; set; }
    public int CurrentOccupancy { get; set; }
    public int? Status { get; set; }
}

public sealed class StudentBuildingRow
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Area { get; set; }
    public int DesignatedGender { get; set; }
    public int TotalRooms { get; set; }
    public int Capacity { get; set; }
}
