using AwesomeAssertions;
using DataUi.Core.Execution;

namespace DataUi.Tests;

public sealed class SchemaChangesTests
{
    [Theory]
    [InlineData("CREATE TABLE t (id int)")]
    [InlineData("select 1;\nalter table t add c int")]
    [InlineData("DROP VIEW IF EXISTS v")]
    [InlineData("EXEC sp_rename 'a', 'b'")]
    [InlineData("create or replace function f() returns int as $$ select 1 $$ language sql")]
    [InlineData("drop table #work")]
    public void DDL_is_a_schema_change(string sql) =>
        SchemaChanges.Detect(sql).Should().Be(new SchemaChange(DatabaseListChanged: false));

    [Theory]
    [InlineData("SELECT * FROM orders")]
    [InlineData("select created_at, drop_reason from t")]
    [InlineData("-- create table t\nselect 1")]
    [InlineData("/* drop view v */ select 1")]
    [InlineData("select 'drop table t', \"create\", [alter], `rename` from t")]
    [InlineData("select $body$ create table t $body$")]
    [InlineData("update t set note = 'it''s a drop' where id = $1")]
    public void Words_in_names_comments_strings_and_quoted_names_are_not(string sql) =>
        SchemaChanges.Detect(sql).Should().BeNull();

    [Theory]
    [InlineData("CREATE DATABASE reporting")]
    [InlineData("drop database if exists reporting")]
    [InlineData("CREATE SCHEMA sales")]
    public void Creating_or_dropping_a_database_changes_the_database_list(string sql) =>
        SchemaChanges.Detect(sql).Should().Be(new SchemaChange(DatabaseListChanged: true));
}
