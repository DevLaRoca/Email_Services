using Mail.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Mail.Test.Db;

public sealed class LocalDbFixture : IAsyncLifetime
{
    private const string DefaultServer = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true";

    private const string SeedSql = """
        SET IDENTITY_INSERT mail.ApiClient ON;
        INSERT mail.ApiClient (ApiClientId, SourceApp, KeyHash, CanSend, CanAdmin) VALUES
            (1, 'tareas-programadas', 0x01, 1, 0),
            (2, 'tareas-programadas', 0x02, 1, 0),
            (3, 'solo-lectura', 0x03, 0, 0),
            (4, 'portal-clientes', 0x04, 1, 0),
            (5, 'datainsight', 0x05, 1, 1);
        SET IDENTITY_INSERT mail.ApiClient OFF;
        INSERT mail.EmailTemplate ([Key], LegacyTemplateId, Description, Subject, Html, DefaultCc, Active) VALUES
            ('estado-cuenta', 12, 'Estado de cuenta', 'Estado {{MES}}', '<p>Hola {{NOMBRE}}</p>', 'copia@dominio.com', 1),
            ('inactiva', NULL, 'Plantilla inactiva', 'Inactiva', '<p>x</p>', NULL, 0);
        """;

    public LocalDbFixture()
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MAIL_TEST_SQL") ?? DefaultServer)
        {
            InitialCatalog = $"MailTest_{Guid.NewGuid():N}",
        };
        ConnectionString = builder.ConnectionString;
    }

    public bool Available { get; private set; }

    public string ConnectionString { get; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await using var context = CreateContext();
            await context.Database.MigrateAsync();
            await ExecuteAsync(SeedSql);
            Available = true;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or TimeoutException)
        {
            Available = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!Available)
        {
            return;
        }

        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private MailDbContext CreateContext() => new(
        new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer(ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
            .Options);
}

[CollectionDefinition("db")]
public sealed class DbTestGroup : ICollectionFixture<LocalDbFixture>;
