using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using SafePermit.Data;
using SafePermit.Data.Entities;

namespace SafePermit.Web.Permits;

/// <summary>Structured isolation plan switch (server configuration only, never read from the browser). It is OFF unless an operator turns it on.</summary>
public sealed record StructuredIsolationOptions(bool Enabled)
{
    public const string SettingName = "Safety:StructuredIsolation:Enabled";
    public static StructuredIsolationOptions From(IConfiguration c) => new(c.GetValue(SettingName, false));
}

/// <summary>Why the structured plan is unavailable. DISABLED: the setting is off. SCHEMA_MISSING: the two tables, their columns, the unique indexes or the migration are not all present.</summary>
public sealed record StructuredIsolationStatus(bool Available, string? Reason, string[] Missing);

/// <summary>
/// Read-only metadata probe for the structured isolation plan. It never migrates, seeds or queries a table that may be missing, so a database without the two tables keeps serving every LEGACY operation.
/// The result is cached for the request.
/// </summary>
public sealed class StructuredIsolationInfrastructure(SafePermitDbContext db, IConfiguration configuration)
{
    public const string MigrationSuffix = "_AddIsolationPlanRevisions";
    public const string Disabled = "DISABLED", SchemaMissing = "SCHEMA_MISSING";
    private Task<StructuredIsolationStatus>? _state;
    public Task<StructuredIsolationStatus> StatusAsync(CancellationToken cancel) => _state ??= ReadAsync(cancel);

    private async Task<StructuredIsolationStatus> ReadAsync(CancellationToken cancel)
    {
        if (!StructuredIsolationOptions.From(configuration).Enabled) return new StructuredIsolationStatus(false, Disabled, []);
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in new[] { typeof(IsolationPlanRevision), typeof(IsolationPlanPoint) })
        {
            var entity = db.Model.FindEntityType(type)!; var table = entity.GetTableName()!; var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
            required.Add("TABLE:dbo." + table);
            foreach (var property in entity.GetProperties()) required.Add("COLUMN:dbo." + table + "." + property.GetColumnName(store));
            foreach (var index in entity.GetIndexes().Where(index => index.IsUnique)) required.Add("INDEX:" + table + ":" + index.GetDatabaseName());
        }
        var objects = new HashSet<string>(StringComparer.Ordinal); var applied = new HashSet<string>(StringComparer.Ordinal);
        var connection = db.Database.GetDbConnection(); var opened = connection.State != ConnectionState.Open;
        try
        {
            if (opened) await connection.OpenAsync(cancel);
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();   // the evidence read runs inside a transaction
            command.CommandText = """
SELECT 'TABLE:dbo.'+t.name FROM sys.tables t WHERE SCHEMA_NAME(t.schema_id)='dbo' AND t.name LIKE 'isolation_plan_%'
UNION ALL SELECT 'COLUMN:dbo.'+t.name+'.'+c.name FROM sys.columns c JOIN sys.tables t ON c.object_id=t.object_id WHERE SCHEMA_NAME(t.schema_id)='dbo' AND t.name LIKE 'isolation_plan_%'
UNION ALL SELECT 'INDEX:'+t.name+':'+i.name FROM sys.indexes i JOIN sys.tables t ON i.object_id=t.object_id WHERE SCHEMA_NAME(t.schema_id)='dbo' AND i.is_unique=1 AND i.is_disabled=0 AND t.name LIKE 'isolation_plan_%';
IF OBJECT_ID(N'dbo.__EFMigrationsHistory',N'U') IS NOT NULL SELECT MigrationId FROM dbo.__EFMigrationsHistory;
ELSE SELECT CAST(NULL AS nvarchar(150)) AS MigrationId WHERE 1=0;
""";
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel)) objects.Add(reader.GetString(0));
            await reader.NextResultAsync(cancel);
            while (await reader.ReadAsync(cancel)) applied.Add(reader.GetString(0));
        }
        finally { if (opened) await connection.CloseAsync(); }
        var missing = required.Except(objects).Order(StringComparer.Ordinal).ToList();
        var migration = db.Database.GetMigrations().SingleOrDefault(name => name.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        if (migration is null || !applied.Contains(migration)) missing.Insert(0, "MIGRATION:" + (migration ?? "*" + MigrationSuffix));
        return missing.Count == 0 ? new StructuredIsolationStatus(true, null, []) : new StructuredIsolationStatus(false, SchemaMissing, [.. missing]);
    }
}
