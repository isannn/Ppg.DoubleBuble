using DbUp;
using DbUp.Engine;
using Npgsql;

namespace DoubleBuble.Core.Catalog;

/// <summary>Миграции схемы через DbUp; журнал — таблица schemaversions.</summary>
public static class Db
{
    /// <summary>Создать БД если нет (коннект к системной базе postgres) и накатить миграции.</summary>
    public static DatabaseUpgradeResult Init(string connectionString)
    {
        EnsureDatabaseExists(connectionString);
        return Migrate(connectionString);
    }

    /// <summary>Накатить недостающие миграции на существующую БД.</summary>
    public static DatabaseUpgradeResult Migrate(string connectionString)
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(Db).Assembly)
            .LogToConsole()
            .Build();
        return upgrader.PerformUpgrade();
    }

    /// <summary>Неприменённые миграции — scan проверяет, что схема актуальна.</summary>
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
        var dbName = builder.Database ?? throw new ArgumentException("connection string без Database");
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
