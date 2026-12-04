using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace TelRem.Controller.Data;

/// <summary>
/// Legt die Datenbank an bzw. ergänzt Tabellen, die in einer älteren Datenbank noch fehlen.
/// Das ersetzt keine echten Migrationen: neue Spalten in vorhandenen Tabellen werden nicht nachgezogen.
/// </summary>
public static class SchemaUpgrade
{
    public static async Task EnsureAsync(TelRemDb db, ILogger logger)
    {
        if (await db.Database.EnsureCreatedAsync()) return; // frisch angelegt – vollständig

        // Dieselben Bausteine, mit denen EF Core die Datenbank anlegt – hier nur für die fehlenden Tabellen
        var model = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());

        var missing = new HashSet<string>();
        foreach (var table in operations.OfType<CreateTableOperation>())
            if (!await TableExistsAsync(db, table.Name))
                missing.Add(table.Name);
        if (missing.Count == 0) return;

        var todo = operations
            .Where(o => o is CreateTableOperation t && missing.Contains(t.Name)
                     || o is CreateIndexOperation i && missing.Contains(i.Table))
            .ToList();

        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(todo, model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);

        logger.LogInformation("Datenbank ergänzt um: {Tables}", string.Join(", ", missing));
    }

    private static async Task<bool> TableExistsAsync(TelRemDb db, string table)
    {
        try
        {
            // Tabellenname stammt aus dem eigenen Modell, nicht aus Benutzereingaben
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"SELECT 1 FROM \"{table}\" WHERE 1 = 0");
#pragma warning restore EF1002
            return true;
        }
        catch (System.Data.Common.DbException)
        {
            return false;
        }
    }
}
