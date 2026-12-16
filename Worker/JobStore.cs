using Microsoft.Data.Sqlite;
using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal sealed record SavedJob(Guid Id, string Fingerprint, string Printer, string Marker,
    int Pages, int Copies, int? PrintJobId, string State)
{
    internal PrintPdfOutput Result() => new(Id, Printer, PrintJobId!.Value, Pages, Copies);
}

// A database belongs to one installation of the runner. Opening it never recreates missing tables.
internal sealed class JobStore : IDisposable
{
    private readonly SqliteConnection _connection;

    internal JobStore(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());

        try
        {
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL";
            command.ExecuteNonQuery();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    internal static void Initialize(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }

        using var store = new JobStore(path);
        using var command = store._connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE jobs (
                id TEXT PRIMARY KEY NOT NULL,
                fingerprint TEXT NOT NULL,
                printer TEXT NOT NULL,
                marker TEXT NOT NULL,
                pages INTEGER NOT NULL,
                copies INTEGER NOT NULL,
                print_job_id INTEGER,
                state TEXT NOT NULL CHECK(state IN ('Submitting','Queued','OutcomeUnknown')),
                updated_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            )
            """;
        command.ExecuteNonQuery();
    }

    internal SavedJob? Find(Guid id)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT fingerprint, printer, marker, pages, copies, print_job_id, state
            FROM jobs WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", id);
        using var row = command.ExecuteReader();
        if (!row.Read())
        {
            return null;
        }

        return new SavedJob(id, row.GetString(0), row.GetString(1), row.GetString(2),
            row.GetInt32(3), row.GetInt32(4), row.IsDBNull(5) ? null : row.GetInt32(5), row.GetString(6));
    }

    // One committed insert before the first call capable of printing. Never hold a DB
    // transaction open while talking to the driver.
    internal bool Reserve(SavedJob job)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO jobs(id, fingerprint, printer, marker, pages, copies, state)
            VALUES($id, $hash, $printer, $marker, $pages, $copies, 'Submitting')
            ON CONFLICT(id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$id", job.Id);
        command.Parameters.AddWithValue("$hash", job.Fingerprint);
        command.Parameters.AddWithValue("$printer", job.Printer);
        command.Parameters.AddWithValue("$marker", job.Marker);
        command.Parameters.AddWithValue("$pages", job.Pages);
        command.Parameters.AddWithValue("$copies", job.Copies);
        return command.ExecuteNonQuery() == 1;
    }

    internal void Update(Guid id, int? printJobId, string state)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            UPDATE jobs SET print_job_id = $number, state = $state, updated_utc = CURRENT_TIMESTAMP
            WHERE id = $id AND state = 'Submitting'
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$number", (object?)printJobId ?? DBNull.Value);
        command.Parameters.AddWithValue("$state", state);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new PrintFailure("RegistryUnavailable");
        }
    }

    public void Dispose() => _connection.Dispose();
}
