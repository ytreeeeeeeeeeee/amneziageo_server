using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AmneziaGeo.Server.Tests;

public class DatabaseOpeningTests
{
    private const int Openers = 8;

    private const int Rounds = 3000;

    [Fact]
    public void ConnectionsOpenedAtOnceNeverShareOneConnectionOfSqlite()
    {
        var folder = Directory.CreateTempSubdirectory("amneziageo-opening-");
        var file = Path.Combine(folder.FullName, "one.db");
        var text = $"Data Source={file}";
        try
        {
            var shared = 0;
            for (var round = 0; round < Rounds; round++)
            {
                using (var clear = new SqliteConnection(text))
                {
                    SqliteConnection.ClearPool(clear);
                }

                var connections = new SqliteConnection[Openers];
                using var start = new Barrier(Openers);
                var threads = Enumerable.Range(0, Openers).Select(at => new Thread(() =>
                {
                    var connection = new SqliteConnection(text);
                    start.SignalAndWait();
                    connection.Open();
                    connections[at] = connection;
                })).ToArray();
                foreach (var thread in threads)
                {
                    thread.Start();
                }

                foreach (var thread in threads)
                {
                    thread.Join();
                }

                var distinct = connections.Select(one => one.Handle!.DangerousGetHandle()).Distinct().Count();
                if (distinct < Openers)
                {
                    shared++;
                }

                foreach (var connection in connections)
                {
                    connection.Dispose();
                }
            }

            Assert.Equal(0, shared);
        }
        finally
        {
            Pools.ClearUnder(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CancelingAnOpenDoesNotBlockTheNextWrite()
    {
        using var bench = new Bench();
        using var canceled = new CancellationTokenSource();
        using var connection = new CanceledSqliteConnection(canceled);
        using var scope = bench.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Database.SetDbConnection(connection);

        const string query = "SELECT 1";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => context.Database.ExecuteSqlRawAsync(query, canceled.Token)).ConfigureAwait(false);
        Assert.True(canceled.IsCancellationRequested);

        await CheckWriteAsync(bench.Db).ConfigureAwait(false);
    }

    [Fact]
    public async Task FailedOpenDoesNotBlockTheNextWrite()
    {
        using var bench = new Bench();
        using var scope = bench.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var missing = $"Data Source={bench.DatabasePath}.missing;Mode=ReadWrite;Pooling=False";
        context.Database.SetConnectionString(missing);

        var error = await Assert.ThrowsAsync<SqliteException>(
            () => context.Database.OpenConnectionAsync()).ConfigureAwait(false);
        Assert.Equal(14, error.SqliteErrorCode);

        await CheckWriteAsync(bench.Db).ConfigureAwait(false);
    }

    [Fact]
    public async Task ASecondContextCanWriteWhileAnotherOpens()
    {
        using var bench = new Bench();
        using var connection = new PausedSqliteConnection();
        using var scope = bench.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Database.SetDbConnection(connection);

        var timeout = TimeSpan.FromSeconds(15);
        using var deadline = new CancellationTokenSource(timeout);
        var opening = context.Database.OpenConnectionAsync(deadline.Token);
        try
        {
            await connection.Started.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            await CheckWriteAsync(bench.Db).ConfigureAwait(false);
        }
        finally
        {
            connection.Resume.TrySetResult();
            await opening.ConfigureAwait(false);
        }
    }

    private static async Task CheckWriteAsync(AppDbContext context)
    {
        var timeout = TimeSpan.FromSeconds(5);
        using var deadline = new CancellationTokenSource(timeout);
        const string create = "CREATE TABLE Recovery (Id INTEGER PRIMARY KEY)";
        await context.Database.ExecuteSqlRawAsync(create, deadline.Token).ConfigureAwait(false);
        const string insert = "INSERT INTO Recovery DEFAULT VALUES";
        var inserted = await context.Database.ExecuteSqlRawAsync(insert, deadline.Token).ConfigureAwait(false);

        Assert.Equal(1, inserted);
    }

    private sealed class CanceledSqliteConnection : SqliteConnection
    {
        private readonly CancellationTokenSource _canceled;

        /// <summary>
        /// ctor
        /// </summary>
        public CanceledSqliteConnection(CancellationTokenSource canceled)
            : base("Data Source=:memory:")
        {
            _canceled = canceled;
        }

        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            _canceled.Cancel();

            return base.OpenAsync(cancellationToken);
        }
    }

    private sealed class PausedSqliteConnection : SqliteConnection
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// ctor
        /// </summary>
        public PausedSqliteConnection()
            : base("Data Source=:memory:")
        {
        }

        public override async Task OpenAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await base.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
