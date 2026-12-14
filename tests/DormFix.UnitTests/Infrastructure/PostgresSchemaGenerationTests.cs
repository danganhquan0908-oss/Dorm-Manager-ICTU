using DormFix.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Infrastructure;

public sealed class PostgresSchemaGenerationTests
{
    [Fact]
    public void Generated_postgresql_create_script_converts_all_sql_server_brackets_in_indexes_and_check_constraints()
    {
        var options = new DbContextOptionsBuilder<DormFixDbContext>()
            .UseNpgsql("Host=localhost;Database=dormfix;Username=postgres;Password=postgres")
            .Options;

        using var ctx = new DormFixDbContext(options);
        var ddl = ctx.Database.GenerateCreateScript();

        ddl.Should().NotBeNullOrWhiteSpace();
        ddl.Should().NotContain("[", "PostgreSQL DDL must not contain SQL Server bracket identifiers");
        ddl.Should().NotContain("]", "PostgreSQL DDL must not contain SQL Server bracket identifiers");

        ddl.Should().Contain("CREATE TABLE operational_notices");
        ddl.Should().Contain("CREATE TABLE notice_targets");
        ddl.Should().Contain("CREATE TABLE room_utility_bills");
        ddl.Should().Contain("CREATE TABLE incident_reports");
        ddl.Should().Contain("\"TargetScope\" IN (1, 2, 3)");
        ddl.Should().Contain("(\"BuildingId\" IS NOT NULL AND \"RoomId\" IS NULL) OR (\"BuildingId\" IS NULL AND \"RoomId\" IS NOT NULL)");
        ddl.Should().Contain("\"Status\" = 1");
    }
}
