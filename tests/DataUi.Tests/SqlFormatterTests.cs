using AwesomeAssertions;
using DataUi.App.Views.Highlighting;
using DataUi.Core.Connections;
using DataUi.Core.Formatting;

namespace DataUi.Tests;

public sealed class SqlFormatterTests
{
    private static readonly (DatabasePlatformKind Platform, string Sql)[] Samples =
    [
        (DatabasePlatformKind.SqlServer, "select o.id,c.name ,sum(o.total) as total from dbo.orders o inner join crm.customer c on c.id=o.customer_id and c.active=1 left join x on x.id = o.x where o.created between '2026-01-01' and '2026-12-31' and (o.status='open' or o.status = 'held') group by o.id,c.name having sum(o.total)>100 order by total desc"),
        (DatabasePlatformKind.SqlServer, "-- header\nselect case when a=1 then 'one' when a=2 then 'two' else 'many' end as label, (select max(x) from t2 where t2.id=t.id) as mx from t where exists(select 1 from u where u.id=t.id) and id in (1,2,3)"),
        (DatabasePlatformKind.SqlServer, "with recent as (select * from orders where created > dateadd(day,-7,getdate())), big as (select * from recent where total>1000) select * from big union all select * from recent; update t set a=1,b='x' where id=@id;\ndelete from t where id=-1\nGO\ninsert into t (a,b) values (1,'it''s'),(2,'two')"),
        (DatabasePlatformKind.SqlServer, "create table dbo.t (id int identity(1,1) not null primary key, name nvarchar(50) null, parent_id int references dbo.t(id) on delete cascade, constraint ck check (id>0))"),
        (DatabasePlatformKind.SqlServer, "SELECT TOP (10) * FROM [order details] WITH (NOLOCK) /* inline */ WHERE a IS NOT NULL ORDER BY a SET NOCOUNT ON DECLARE @a int = 1, @b int = 2 IF @a = 1 PRINT 'one' ELSE IF @a = 2 PRINT 'two'"),
        (DatabasePlatformKind.PostgreSql, "select id, data->>'name' as name, created::date from public.t where data @> '{\"a\":1}' and id = $1 limit 10 offset 5;\ncreate function f() returns int as $$ select 1; $$ language sql;"),
        (DatabasePlatformKind.PostgreSql, "insert into t (a) values (E'it\\'s'), ('select from where') returning id, a"),
        (DatabasePlatformKind.MySql, "select `order`.id, \"text\" from `order` where note = 'a\\'b' # trailing\nand id > 1"),
        (DatabasePlatformKind.Sqlite, "select count(*) from t where name glob 'a*' and id between ? and :max"),
    ];

    public static TheoryData<DatabasePlatformKind, string> Corpus
    {
        get
        {
            var data = new TheoryData<DatabasePlatformKind, string>();
            foreach (var (platform, sql) in Samples)
            {
                data.Add(platform, sql);
            }

            return data;
        }
    }

    [Fact]
    public void A_messy_query_is_laid_out_clause_by_clause()
    {
        Format(Samples[0], DatabasePlatformKind.SqlServer).Should().Be(
            """
            SELECT
                o.id,
                c.name,
                sum(o.total) AS total
            FROM
                dbo.orders o
                INNER JOIN crm.customer c ON c.id = o.customer_id
                    AND c.active = 1
                LEFT JOIN x ON x.id = o.x
            WHERE
                o.created BETWEEN '2026-01-01' AND '2026-12-31'
                AND (o.status = 'open' OR o.status = 'held')
            GROUP BY
                o.id,
                c.name
            HAVING
                sum(o.total) > 100
            ORDER BY
                total DESC
            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Case_blocks_and_subqueries_are_indented_and_statements_separated()
    {
        Format(Samples[1], DatabasePlatformKind.SqlServer).Should().StartWith(
            """
            -- header
            SELECT
                CASE
                    WHEN a = 1 THEN 'one'
                    WHEN a = 2 THEN 'two'
                    ELSE 'many'
                END AS label,
                (
                    SELECT
            """.ReplaceLineEndings("\n"));
        Format(Samples[4], DatabasePlatformKind.SqlServer).Should().EndWith(
            """
            ORDER BY
                a

            SET NOCOUNT ON

            DECLARE @a int = 1, @b int = 2

            IF @a = 1 PRINT 'one' ELSE IF @a = 2 PRINT 'two'
            """.ReplaceLineEndings("\n"));
        Format(Samples[3], DatabasePlatformKind.SqlServer).Should().Be(
            """
            CREATE TABLE dbo.t (
                id int identity(1, 1) NOT NULL PRIMARY KEY,
                name nvarchar(50) NULL,
                parent_id int REFERENCES dbo.t (id) ON DELETE CASCADE,
                CONSTRAINT ck CHECK (id > 0)
            )
            """.ReplaceLineEndings("\n"));
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void Formatting_keeps_every_token_and_a_second_pass_changes_nothing(DatabasePlatformKind platform, string sql)
    {
        var formatted = Format(sql, platform);

        formatted.Should().NotBeNull("the formatter checks it kept every token");
        Format(formatted!, platform).Should().Be(formatted);
    }

    [Fact]
    public void Strings_comments_and_quoted_names_are_kept_exactly()
    {
        var formatted = Format(Samples[7], DatabasePlatformKind.MySql)!;

        formatted.Should().Contain("note = 'a\\'b' # trailing\n    AND id > 1").And.Contain("`order`.id").And.Contain("\"text\"");
        Format(Samples[6], DatabasePlatformKind.PostgreSql).Should().Contain("(E'it\\'s'),\n    ('select from where')");
    }

    [Fact]
    public void A_mysql_client_DELIMITER_script_is_left_alone() =>
        Format("DELIMITER ;;\nCREATE PROCEDURE p() BEGIN SELECT 1; END ;;\nDELIMITER ;", DatabasePlatformKind.MySql).Should().BeNull();

    private static string? Format(string sql, DatabasePlatformKind platform) => SqlFormatter.Format(sql, platform, SqlGrammars.KeywordsFor(platform));

    private static string Format((DatabasePlatformKind Platform, string Sql) sample, DatabasePlatformKind platform) => Format(sample.Sql, platform)!;
}
