using DbUp;
using DbUp.Engine;
using Npgsql;

namespace DoubleBuble.Core.Catalog;

/// <summary>Schema migrations via DbUp; journal table: schemaversions.</summary>
public static class Db
{
    /// <summary>Create DB if missing (via postgres maintenance db) and apply migrations.</summary>
    public static DatabaseUpgradeResult Init(string connectionString)
    {
        EnsureDatabaseExists(connectionString);
        return Migrate(connectionString);
    }

    /// <summary>Apply pending migrations to an existing DB.</summary>
    public static DatabaseUpgradeResult Migrate(string connectionString)
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(Db).Assembly)
            .LogToConsole()
            .Build();
        return upgrader.PerformUpgrade();
    }

    /// <summary>Unapplied migrations — scan checks the schema is current.</summary>
    public static IReadOnlyList<string> PendingMigrations(string connectionString)
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(Db).Assembly)
            .Build();
        return upgrader.GetScriptsToExecute().Select(s => s.Name).ToList();
    }

    private static void EnsureDatabaseExists(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var dbName = builder.Database ?? throw new ArgumentException("connection string has no Database");
        builder.Database = "postgres";

        using var conn = new NpgsqlConnection(builder.ConnectionString);
        conn.Open();
        var exists = (long)(new NpgsqlCommand(
            "select count(*) from pg_database where datname = @d", conn)
        { Parameters = { new("d", dbName) } }.ExecuteScalar() ?? 0L) > 0;
        if (!exists)
            new NpgsqlCommand($"create database \"{dbName}\"", conn).ExecuteNonQuery();
    }
}
