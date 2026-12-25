using Maswadda.Application.Databases;
using Xunit;

namespace Maswadda.Tests.Databases;

public sealed class ReadOnlySqlTests
{
    [Theory]
    [InlineData("SELECT 'DROP TABLE x; DELETE' AS a -- INSERT")]
    [InlineData("select [Update], \"delete\", t.[a]]b;] from dbo.[Insert] t;")]
    [InlineData("/* DROP /* nested */ TABLE */ SELECT 1 ; ; ")]
    [InlineData("WITH a AS (SELECT 1 x), b AS (SELECT 2 x) SELECT * FROM a UNION ALL SELECT * FROM b")]
    [InlineData("WITH r AS (SELECT 1 n UNION ALL SELECT n + 1 FROM r WHERE n < 5) SELECT n FROM r ORDER BY n OFFSET 1 ROWS FETCH NEXT 2 ROWS ONLY OPTION (MAXRECURSION 10)")]
    [InlineData("SELECT TOP 5 N'it''s', 0xDEAD, 1.5e-3, CASE WHEN EXISTS (SELECT 1) THEN 1 ELSE 0 END FROM t WITH (NOLOCK) WHERE a IN (SELECT b FROM c)")]
    [InlineData("SELECT REPLACE(name, 'a', 'b'), updated, created_at, اسم FROM t")]
    public void Reads_AreAllowed(string sql) => Assert.Null(ReadOnlySql.Check(sql, DatabaseKind.SqlServer).Refusal);

    [Theory]
    [InlineData("")]
    [InlineData("-- SELECT 1")]
    [InlineData("INSERT t VALUES (1)")]
    [InlineData("EXEC sp_who")]
    [InlineData("sp_who")]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1 DROP TABLE t")]
    [InlineData("SELECT 1 SELECT 2")]
    [InlineData("SELECT 1\nEXEC('DR' + 'OP TABLE t')")]
    [InlineData("SELECT * INTO #copy FROM t")]
    [InlineData("SELECT 1INTO t")]
    [InlineData("SELECT 1eINTO t")]
    [InlineData("SELECT 0xINTO t")]
    [InlineData("SELECT $INTO t")]
    [InlineData("SELECT 1.INTO t")]
    [InlineData("SELECT 'a'INTO t")]
    [InlineData("SELECT [a]INTO t")]
    [InlineData("SELECT a/**/INTO/**/t FROM b")]
    [InlineData("SELECT a -- x\r\nINTO t FROM b")]
    [InlineData("SELECT '--' INTO t")]
    [InlineData("SELECT '/*' INTO t --*/")]
    [InlineData("SELECT [a]]] INTO t")]
    [InlineData("SELECT 'it''s' INTO t")]
    [InlineData("SELECT a ＩＮＴＯ t FROM b")]
    [InlineData("SELECT a I\u200BNTO t FROM b")]
    [InlineData("WITH a AS (SELECT 1 x) DELETE FROM t")]
    [InlineData("WITH a AS (SELECT 1 x) UPDATE a SET x = 2")]
    [InlineData("WITH a AS (SELECT 1 x) MERGE t USING a ON 1=1 WHEN MATCHED THEN DELETE;")]
    [InlineData("WITH a AS (SELECT 1 x) SELECT * FROM a SELECT 2")]
    [InlineData("SELECT * FROM OPENROWSET('a', 'b', 'c')")]
    [InlineData("SELECT * FROM OPENQUERY(srv, 'DELETE t')")]
    [InlineData("SELECT * FROM OPENDATASOURCE('a', 'b').c.d.e")]
    [InlineData("SELECT NEXT VALUE FOR dbo.s")]
    [InlineData("SELECT 1 WAITFOR DELAY '01:00'")]
    [InlineData("SELECT 1 COMMIT")]
    [InlineData("SELECT * FROM t WITH (TABLOCKX)")]
    [InlineData("SELECT {call sp_who}")]
    [InlineData("SELECT 1 /* open")]
    [InlineData("SELECT 'open")]
    [InlineData("SELECT (1")]
    [InlineData("SELECT 1) SELECT (2")]
    [InlineData("SELECT 1 \0 DROP TABLE t")]
    public void EverythingElse_IsRefused(string sql) => Assert.NotNull(ReadOnlySql.Check(sql, DatabaseKind.SqlServer).Refusal);

    [Theory]
    [InlineData("SELECT open, close, \"set\", `delete` FROM prices LIMIT 5", true)]
    [InlineData("SELECT [a] FROM t", true)]
    [InlineData("SELECT [a]] INTO b", false)]
    [InlineData("SELECT 1; ATTACH 'x.db' AS x", false)]
    [InlineData("ATTACH 'x.db' AS x", false)]
    [InlineData("PRAGMA journal_mode = DELETE", false)]
    [InlineData("WITH a AS (SELECT 1) REPLACE INTO t SELECT * FROM a", false)]
    [InlineData("SELECT load_extension('x')", false)]
    [InlineData("SELECT \"load_extension\"('x')", false)]
    [InlineData("SELECT 1 /* a /* b */ ; DROP TABLE t", false)]
    public void Sqlite_HasItsOwnNamesAndComments(string sql, bool allowed) => Assert.Equal(allowed, ReadOnlySql.Check(sql, DatabaseKind.Sqlite).IsAllowed);

    [Fact]
    public void WhatIsSent_HasNoComments_AndKeepsItsLines() =>
        Assert.Equal("SELECT 1  \n\n, '-- text'", ReadOnlySql.Check("SELECT 1 /* a\nb */\n, '-- text' -- end", DatabaseKind.SqlServer).Sql);

    [Fact]
    public void AVariable_BecomesAParameter_AndNeverText()
    {
        ReadOnlySqlResult check = ReadOnlySql.Check("SELECT * FROM t WHERE a = {{ id }} OR b = {{ID}}AND c={{المدينة}} -- {{no}}", DatabaseKind.SqlServer);
        Assert.Equal([("@maswadda_1", "id"), ("@maswadda_2", "المدينة")], check.Variables.Select(v => (v.Parameter, v.Name)));
        Assert.Equal("SELECT * FROM t WHERE a =  @maswadda_1  OR b =  @maswadda_1 AND c= @maswadda_2", check.Sql);
        Assert.Contains("= {{id}}, not = '{{id}}'", ReadOnlySql.Check("SELECT * FROM t WHERE a = '{{id}}'", DatabaseKind.SqlServer).Refusal, StringComparison.Ordinal);
        Assert.NotNull(ReadOnlySql.Check("SELECT * FROM [{{table}}]", DatabaseKind.SqlServer).Refusal);
        Assert.NotNull(ReadOnlySql.Check("SELECT {{a b}}", DatabaseKind.SqlServer).Refusal);
        Assert.NotNull(ReadOnlySql.Check("SELECT {{a}}INTO t", DatabaseKind.SqlServer).Refusal);
    }
}
