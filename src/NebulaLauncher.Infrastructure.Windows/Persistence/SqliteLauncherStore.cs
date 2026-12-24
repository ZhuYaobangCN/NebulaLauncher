using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Persistence;

public sealed class SqliteLauncherStore(string databasePath) : ILauncherStore
{
    private readonly string _databasePath = Path.GetFullPath(databasePath);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Run(connection =>
    {
        using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(version.ExecuteScalar()) > 1)
            throw new InvalidOperationException("数据库由更新版本创建，请使用更新的 Nebula Launcher。");
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS catalog (id INTEGER PRIMARY KEY CHECK (id = 1), payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS customizations (item_id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK (id = 1), payload TEXT NOT NULL);
            PRAGMA user_version = 1;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }, cancellationToken);

    public Task<CatalogSnapshot> LoadCatalogAsync(CancellationToken cancellationToken = default) =>
        Run(connection => ReadSingleton<CatalogSnapshot>(connection, "catalog") ?? CatalogSnapshot.Empty, cancellationToken);

    public Task SaveCatalogAsync(CatalogSnapshot catalog, CancellationToken cancellationToken = default) =>
        Run(connection => WriteSingleton(connection, "catalog", catalog), cancellationToken);

    public Task<LauncherSettings?> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
        Run(connection => ReadSingleton<LauncherSettings>(connection, "settings"), cancellationToken);

    public Task SaveSettingsAsync(LauncherSettings settings, CancellationToken cancellationToken = default)
    {
        settings.Validate();
        return Run(connection => WriteSingleton(connection, "settings", settings), cancellationToken);
    }

    public Task<IReadOnlyList<UserCustomization>> LoadCustomizationsAsync(CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<UserCustomization>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT payload FROM customizations ORDER BY item_id";
            using var reader = command.ExecuteReader();
            var result = new List<UserCustomization>();
            while (reader.Read())
                result.Add(JsonSerializer.Deserialize<UserCustomization>(reader.GetString(0), JsonOptions)
                    ?? throw new InvalidDataException("布局数据为空。"));
            return result;
        }, cancellationToken);

    public Task SaveCustomizationAsync(UserCustomization customization, CancellationToken cancellationToken = default) =>
        SaveCustomizationsAsync([customization], cancellationToken);

    public Task SaveCustomizationsAsync(IReadOnlyList<UserCustomization> customizations, CancellationToken cancellationToken = default) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            foreach (var customization in customizations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO customizations (item_id, payload) VALUES ($id, $payload)
                    ON CONFLICT(item_id) DO UPDATE SET payload = excluded.payload
                    """;
                command.Parameters.AddWithValue("$id", customization.ItemId);
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(customization, JsonOptions));
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            return true;
        }, cancellationToken);

    private Task<T> Run<T>(Func<SqliteConnection, T> operation, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            DefaultTimeout = 5,
            Pooling = false
        }.ToString());
        connection.Open();
        cancellationToken.ThrowIfCancellationRequested();
        return operation(connection);
    }, cancellationToken);

    public Task SaveSnapshotAsync(CatalogSnapshot catalog, IReadOnlyList<UserCustomization> customizations, CancellationToken cancellationToken = default) => Run(connection =>
    {
        using var transaction = connection.BeginTransaction();
        WriteSingleton(connection, "catalog", catalog, transaction);
        foreach (var customization in customizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT INTO customizations (item_id, payload) VALUES ($id, $payload) ON CONFLICT(item_id) DO UPDATE SET payload = excluded.payload";
            command.Parameters.AddWithValue("$id", customization.ItemId); command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(customization, JsonOptions)); command.ExecuteNonQuery();
        }
        cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); return true;
    }, cancellationToken);

    private static T? ReadSingleton<T>(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT payload FROM {table} WHERE id = 1";
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json, JsonOptions) : default;
    }

    private static int WriteSingleton<T>(SqliteConnection connection, string table, T value, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Table names are private constants; all user data is bound as a parameter.
        command.CommandText = $"INSERT INTO {table} (id, payload) VALUES (1, $payload) ON CONFLICT(id) DO UPDATE SET payload = excluded.payload";
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, JsonOptions));
        return command.ExecuteNonQuery();
    }
}
