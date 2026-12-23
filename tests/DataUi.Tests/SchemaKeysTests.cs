using System.Data.Common;
using AwesomeAssertions;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class SchemaKeysTests
{
    [Fact]
    public async Task SQLite_keys_resolve_a_foreign_key_that_names_no_columns_to_the_target_primary_key()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await using (var connection = await environment.Connections.OpenAsync(environment.SampleProfile, "main", CancellationToken.None))
        {
            await ExecuteAsync(connection,
                """
                CREATE TABLE k_parent (a INTEGER NOT NULL, b INTEGER NOT NULL, label TEXT, PRIMARY KEY (a, b));
                CREATE TABLE k_child (id INTEGER PRIMARY KEY, pa INTEGER, pb INTEGER, FOREIGN KEY (pa, pb) REFERENCES k_parent);
                CREATE TABLE k_note (id INTEGER PRIMARY KEY, customer INTEGER REFERENCES customer (customer_id));
                """);
        }

        var service = new SchemaService(environment.Connections, environment.Store, TimeProvider.System);
        var schema = await service.GetSchemaAsync(environment.SampleProfile, "main", refresh: true, CancellationToken.None);

        schema.Objects.Single(item => item.Name == "k_parent").Columns.Where(column => column.IsPrimaryKey).Select(column => column.Name).Should().Equal("a", "b");
        schema.Relationships.Select(item => (item.FromTable, string.Join(",", item.FromColumns), item.ToTable, string.Join(",", item.ToColumns)))
            .Should().BeEquivalentTo([("k_child", "pa,pb", "k_parent", "a,b"), ("k_note", "customer", "customer", "customer_id")]);

        var cached = (await environment.Store.GetSchemaAsync(environment.SampleProfile.Id, "main"))!;
        schema.TableItems.Should().Contain(new TableItem(null, "k_child", "k_child#0", TableItemKind.ForeignKey, "foreign key", "pa, pb", "references k_parent (a, b)"));
        cached.TableItems.Should().BeEquivalentTo(schema.TableItems);
        cached.Relationships.Should().BeEquivalentTo(schema.Relationships, "the cache keeps keys and relationships");
        cached.Objects.Single(item => item.Name == "k_parent").Columns.Count(column => column.IsPrimaryKey).Should().Be(2);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
