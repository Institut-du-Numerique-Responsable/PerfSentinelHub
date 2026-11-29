using Microsoft.Data.Sqlite;

namespace PerfSentinelHub.Tests.Support;

internal static class TestPool
{
    /// <summary>
    ///     Releases the pooled handles of one test database. Test classes run in parallel, and
    ///     <c>SqliteConnection.ClearAllPools()</c> disposes a handle another class has just been handed.
    /// </summary>
    internal static void ClearFor(string databasePath)
    {
        // Pools are keyed by the exact connection string, so each shape the suite opens a file
        // with has its own pool: HubDatabase.OpenConnectionAsync, the read-only HubBackup and
        // its checks, and a bare seed. A pool left behind keeps the file open, which Linux
        // tolerates on delete and Windows refuses.
        string[] connectionStrings =
        [
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = true
            }.ToString(),
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString(),
            $"Data Source={databasePath}"
        ];
        foreach (var connectionString in connectionStrings)
        {
            using var own = new SqliteConnection(connectionString);
            SqliteConnection.ClearPool(own);
        }
    }

    /// <summary>Deletes a test database and its WAL files, once its pools let go of them.</summary>
    internal static void DeleteDatabase(string databasePath)
    {
        Release(databasePath, () =>
        {
            File.Delete(databasePath);
            File.Delete($"{databasePath}-shm");
            File.Delete($"{databasePath}-wal");
        });
    }

    /// <summary>Deletes a test workspace that holds a database, once its pools let go of it.</summary>
    internal static void DeleteWorkspace(string directory, string databasePath)
    {
        Release(databasePath, () =>
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        });
    }

    // Windows refuses to delete a file a handle still holds, and a background worker can hand its last
    // connection back to the pool just after the host stopped: the pool is cleared again on each try.
    // Linux unlinks an open file without a word, so past the tries Windows leaves it in the temp
    // directory as well, rather than failing a test over its cleanup.
    private static void Release(string databasePath, Action delete)
    {
        for (var attempt = 1; attempt <= 20; attempt++)
        {
            ClearFor(databasePath);
            try
            {
                delete();
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
