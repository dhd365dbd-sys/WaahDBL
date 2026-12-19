# SQL 证据库（文档写作唯一 SQL 来源）

> 本文件里的每条 SQL 都逐字取自 `Sources/tests/` 下 Golden / 渲染测试的断言字符串。
> 这些断言在测试基线内通过，等于真实 `ToRendered().Sql`。
> **写作规矩**：表格里的 SQL 只能从本文件抄；本文件标 `⚠` 的地方必须原样标注「暂无 Golden 用例，待补」或「仅片段/单方言断言」，不许脑补成整句。
> 出处路径均相对 `Sources/tests/`。

---

## 05 Context / 06 From-Join / 07 Where / 08 投影

### 05 最简构造（方言引用符差异）
C#: `db.From<TinyProbe>().ToRendered().Sql`
- SS `SELECT [Id], [lot_no] FROM [dbo].[tiny]`
- PG `SELECT "Id", "lot_no" FROM "dbo"."tiny"`
- MY `SELECT \`Id\`, \`lot_no\` FROM \`dbo\`.\`tiny\``
- OR `SELECT "Id", "lot_no" FROM "dbo"."tiny"`
- LT `SELECT "Id", "lot_no" FROM "dbo"."tiny"`
出处: SqlServer/SqlServerGoldenTests.cs:34, PostgreSql/PostgreSqlGoldenTests.cs:30, MySql/MySqlGoldenTests.cs:29, Oracle/OracleGoldenTests.cs:34, Sqlite/SqliteGeneratedGoldenTests.cs:34

### 05 带别名（Oracle 无 AS）
C#: `db.From<TinyProbe>("t").ToRendered().Sql`
- SS `SELECT [t].[Id], [t].[lot_no] FROM [dbo].[tiny] AS [t]`
- PG `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" AS "t"`
- MY `SELECT \`t\`.\`Id\`, \`t\`.\`lot_no\` FROM \`dbo\`.\`tiny\` AS \`t\``
- OR `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" "t"`
- LT `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" AS "t"`
出处: SqlServerGoldenTests.cs:45, PostgreSqlGoldenTests.cs:41, MySqlGoldenTests.cs:40, OracleGoldenTests.cs:50, SqliteGeneratedGoldenTests.cs:45
点评: Oracle 写 `AS` 会 ORA-00933。

### 06 INNER JOIN（表位 + 别名 + 匿名投影，五方言齐）
C#: `db.From<TinyProbe,TinyProbe>(db.Table("tiny_202601","o"), db.Table("tiny_202602","i")).InnerJoin<...>((o,i)=>o.Id==i.Id).Select((o,i)=>new{o.Id,o.LotNo,RightId=i.Id,RightLotNo=i.LotNo}).ToRendered().Sql`
- SS `SELECT [o].[Id], [o].[lot_no] AS [LotNo], [i].[Id] AS [RightId], [i].[lot_no] AS [RightLotNo] FROM [dbo].[tiny_202601] AS [o] INNER JOIN [dbo].[tiny_202602] AS [i] ON [o].[Id] = [i].[Id]`
- PG `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" AS "o" INNER JOIN "dbo"."tiny_202602" AS "i" ON "o"."Id" = "i"."Id"`
- MY `SELECT \`o\`.\`Id\`, \`o\`.\`lot_no\` AS \`LotNo\`, \`i\`.\`Id\` AS \`RightId\`, \`i\`.\`lot_no\` AS \`RightLotNo\` FROM \`dbo\`.\`tiny_202601\` AS \`o\` INNER JOIN \`dbo\`.\`tiny_202602\` AS \`i\` ON \`o\`.\`Id\` = \`i\`.\`Id\``
- OR `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" "o" INNER JOIN "dbo"."tiny_202602" "i" ON "o"."Id" = "i"."Id"`
- LT `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" AS "o" INNER JOIN "dbo"."tiny_202602" AS "i" ON "o"."Id" = "i"."Id"`
出处: CrossDialect/36-TableOverrideRenderingTests.cs:85-101

### 06 RIGHT JOIN（五方言齐）/ FULL JOIN（MySQL 否决）
C#: RIGHT JOIN `.RightJoin<...>((o,d)=>o.Id==d.OrderId).Select((o,d)=>new{o.Id,d.Qty})`
- SS `SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o] RIGHT JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]`
- PG `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" RIGHT JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"`
- MY `SELECT \`o\`.\`Id\`, \`d\`.\`qty\` AS \`Qty\` FROM \`dbo\`.\`t_order\` AS \`o\` RIGHT JOIN \`dbo\`.\`t_detail\` AS \`d\` ON \`o\`.\`Id\` = \`d\`.\`order_id\``
- OR `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" "o" RIGHT JOIN "dbo"."t_detail" "d" ON "o"."Id" = "d"."order_id"`
- LT `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" RIGHT JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"`
FULL JOIN: SS/PG/OR/LT 同形 `FULL JOIN`；MY `构建期否决 Feature=SupportsFullJoin`
出处: CrossDialect/17-JoinRenderingTests.cs:47-72（RIGHT）, 102-121（FULL）, 168-204（否决）

### 06 LEFT JOIN 派生表（五方言齐）
出处: CrossDialect/09-SubQueryRenderingTests.cs:68-91（SQL 见本文件「12」段同一条，形态一致：只差引用符/Oracle 无 AS）

### 07 Where 参数化（Oracle 用 `:`）
C#: `db.From<TinyProbe>().Where(x=>x.LotNo=="L001").ToRendered().Sql`（断言 `DoesNotContain("L001")`）
- SS `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE [lot_no] = @p0`
- PG `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = @p0`
- MY `SELECT \`Id\`, \`lot_no\` FROM \`dbo\`.\`tiny\` WHERE \`lot_no\` = @p0`
- OR `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = :p0`
- LT `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = @p0`
出处: SqlServerGoldenTests.cs:58, PostgreSqlGoldenTests.cs:54, MySqlGoldenTests.cs:53, OracleGoldenTests.cs:63, SqliteGeneratedGoldenTests.cs:58

### 07 WhereIf(false)（五方言齐，与不写 Where 逐字节同）
- SS `SELECT [Id], [lot_no] FROM [dbo].[tiny]` / PG `SELECT "Id", "lot_no" FROM "dbo"."tiny"` / MY `SELECT \`Id\`, \`lot_no\` FROM \`dbo\`.\`tiny\`` / OR `SELECT "Id", "lot_no" FROM "dbo"."tiny"` / LT `SELECT "Id", "lot_no" FROM "dbo"."tiny"`
出处: CrossDialect/26-PageRenderingTests.cs:106-116; Core.Tests/WhereIfPageTests.cs:60-66

### 07 Where+排序+Take（五方言齐）
- SS `SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE [lot_no] = @p0 ORDER BY [Id]`
- PG `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = @p0 ORDER BY "Id" LIMIT 5`
- MY `SELECT \`Id\`, \`lot_no\` AS \`LotNo\` FROM \`dbo\`.\`tiny\` WHERE \`lot_no\` = @p0 ORDER BY \`Id\` LIMIT 5`
- OR `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = :p0 ORDER BY "Id" FETCH FIRST 5 ROWS ONLY`
- LT `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = @p0 ORDER BY "Id" LIMIT 5`
出处: CrossDialect/02-CrossDialectGoldenTests.cs:63-80

### 07 IN 列表（缺口）
LT `SELECT "Id", "lot_no", "Barcode", "Seq", "qty", "created_at" FROM "dbo"."tb_PP_Lotdetail" WHERE "Seq" IN (@p0, @p1, @p2)`（Sqlite/SqliteCoreGoldenTests.cs:85-93）；OR 仅片段断言 `IN (:p0, `、`) OR "Id" IN (:p1000, `、`:p1499)`（CrossDialect/58-InChunkingTests.cs:121-123,185-186）；其余三家 ⚠无整句 Golden。

### 08 实体投影 Select(x=>x)（五方言齐）
- SS `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny_202601]`
- PG `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"`
- MY `SELECT \`Id\`, \`lot_no\` AS \`LotNo\` FROM \`dbo\`.\`tiny_202601\``
- OR `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"`
- LT `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"`
出处: CrossDialect/36-TableOverrideRenderingTests.cs:66-79
点评: `Id` 同名省略 AS，`lot_no`→`LotNo` 保留 AS。

### 08 匿名部分投影 new{Id,LotNo} + OrderBy（五方言整句）
C#: `db.From<TinyProbe>("t").Select(t => new { t.Id, t.LotNo }).OrderBy(r => new object[] { r.LotNo, r.Id.Desc() })`
- SS `SELECT [t].[Id], [t].[lot_no] AS [LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [LotNo], [Id] DESC`
- PG `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" AS "t" ORDER BY "LotNo" NULLS FIRST, "Id" DESC`
- MY ``SELECT `t`.`Id`, `t`.`lot_no` AS `LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `LotNo`, `Id` DESC``
- OR `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" "t" ORDER BY "LotNo" NULLS FIRST, "Id" DESC`
- LT `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" AS "t" ORDER BY "LotNo", "Id" DESC`
出处: CrossDialect/24-OrderByArrayRenderingTests.cs:129-149（`投影后排序_引用结果列别名_五方言对照`，:147 Assert.Equal）。点评: `t.Id` 同名省略 AS；`lot_no`→`LotNo` 保留 AS；PG/OR 的 `NULLS FIRST` 是默认排序差异。注：这是带 ORDER BY 的整句；不带排序的纯投影整句仍只有 TestDialect。

### 08 部分投影/别名省略（其余形状仅 TestDialect）
`SELECT "lot_no" FROM "dbo"."t_order"` / `SELECT "Id", "lot_no" AS "Name", "qty" AS "Qty" FROM "dbo"."t_order"` / `SELECT "Id", "status" AS "Status" FROM "dbo"."t_order"` / 整实体多表 `SELECT "o"."Id" AS "o_Id", ... FROM "dbo"."t_whole_order" AS "o" INNER JOIN "dbo"."t_whole_cust" AS "c" ON "o"."cust_id" = "c"."Id"`
出处: Core.Tests/CoreQueryRenderingTests.cs:28-63, ColumnAliasOmitTests.cs:33-72, WholeEntityProjectionTests.cs:100-128。这些形状五方言 ⚠无 Golden（别名省略规则五家渲染器恒开启，但断言只在 TestDialect）。

---

## 09 分页（Page/Take/Skip）

### 09 Page(2,10) 五方言（逐字）
C#: `.Select(x=>x).OrderBy<TinyProbe>(x=>new object[]{x.Id}).Page(2,10)`
- SS `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id] OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY`
- PG `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10 OFFSET 10`
- MY `SELECT \`Id\`, \`lot_no\` AS \`LotNo\` FROM \`dbo\`.\`tiny\` ORDER BY \`Id\` LIMIT 10 OFFSET 10`
- OR `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY`
- LT `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10 OFFSET 10`
出处: CrossDialect/26-PageRenderingTests.cs:59-78

### 09 Page(1,10) 退化成 take-only（无 OFFSET 0）
- SS `SELECT TOP (10) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]`
- PG `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10`
- MY `SELECT \`Id\`, \`lot_no\` AS \`LotNo\` FROM \`dbo\`.\`tiny\` ORDER BY \`Id\` LIMIT 10`
- OR `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" FETCH FIRST 10 ROWS ONLY`
- LT `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10`
出处: CrossDialect/26-PageRenderingTests.cs:80-102

### 09 守卫
- SS `Skip(10).Take(5)` 无 ORDER BY → 构建期抛 `Feature="分页"`，报文含 "ORDER BY"（26-PageRenderingTests.cs:151-167）。
- SS 只 `Take(5)` 无 ORDER BY → `SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny]`，不含 OFFSET（:129-144）。
- 其余四家 Skip+Take 无 ORDER BY 照常渲染（:169-180）。

---

## 10 集合运算（多为片段断言）

- 差集关键字：SS/PG/MY/LT `" EXCEPT "`、OR `" MINUS "`（16-SetOperationRenderingTests.cs:56-99）。
- UNION / UNION ALL / INTERSECT：五家同形 `" UNION "` / `" UNION ALL "` / `" INTERSECT "`（:104-122）。
- compound 结尾分页：SS `" OFFSET 0 ROWS FETCH NEXT 10 ROWS ONLY"`、PG/MY/LT `" LIMIT 10"`、OR `" FETCH FIRST 10 ROWS ONLY"`（:133-158）。
- 四算子串联：SS/PG/MY `" EXCEPT "`、OR `" MINUS "`、LT ⚠无 golden（45-SetOperationAppendTests.cs:111-136）。
- SQLite 集合运算括号构建期否决（16 号 :268,299）；集合列数/列义守卫（47 号、51 号，均 Feature/片段断言）。
- ⚠ 本组无一条整句 Assert.Equal Golden，只有片段/结尾/守卫断言。出处均为 CrossDialect/ 下 16/45/47/51 号文件。

---

## 11 分组 / Having / 聚合

### 11 分组聚合（五方言整句）
C#: `db.From<PpLotDetail>("o").GroupBy(x=>new object[]{x.LotNo}).Select(x=>new{Cnt=Sql.Count(),Total=Sql.Sum(x.Qty)})`
- SS `SELECT COUNT(*) AS [Cnt], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]`
- PG `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"`
- MY ``SELECT COUNT(*) AS `Cnt`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` ``
- OR `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no"`
- LT `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"`
出处: CrossDialect/14-GroupByRenderingTests.cs:33-62

### 11 分组 + Having（五方言整句，Oracle 参数 `:`）
- SS `SELECT [o].[lot_no] AS [LotNo], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no] HAVING SUM([o].[qty]) > @p0`
- PG `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > @p0`
- MY ``SELECT `o`.`lot_no` AS `LotNo`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` HAVING SUM(`o`.`qty`) > @p0``
- OR `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > :p0`
- LT `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > @p0`
出处: CrossDialect/14-GroupByRenderingTests.cs:64-94

### 11 StringAgg 无排序（函数名三派，五方言整句）
- SS `SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], ',') AS [Names] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]`
- PG `SELECT "o"."lot_no" AS "LotNo", STRING_AGG("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"`
- MY ``SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` SEPARATOR ',') AS `Names` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` ``
- OR `SELECT "o"."lot_no" AS "LotNo", LISTAGG("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no"`
- LT `SELECT "o"."lot_no" AS "LotNo", GROUP_CONCAT("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"`
出处: CrossDialect/32-StringAggRenderingTests.cs:77-101

### 11 StringAgg 带排序（三种位置；SQLite 否决）
- SS `... STRING_AGG([o].[Barcode], '|') WITHIN GROUP (ORDER BY [o].[Seq]) AS [Names] ...`
- PG `... STRING_AGG("o"."Barcode", '|' ORDER BY "o"."Seq") AS "Names" ...`
- MY ``... GROUP_CONCAT(`o`.`Barcode` ORDER BY `o`.`Seq` SEPARATOR '|') AS `Names` ...``
- OR `... LISTAGG("o"."Barcode", '|') WITHIN GROUP (ORDER BY "o"."Seq") AS "Names" ...`
- LT 构建期否决（报文含 `3.44.0`/`AllowStringAggOrderByDowngrade`/`GROUP_CONCAT`，未断言 Feature）
出处: CrossDialect/32-StringAggRenderingTests.cs:114-137, 155-170

### 11 其余
- 条件聚合：仅片段 `"SUM(CASE WHEN"`/`"COUNT(CASE WHEN"`/`"THEN 1 END"`，断言不含 `"FILTER"`（64-ConditionalAggregateTests.cs:57-86，五方言）。
- GROUPING SETS/ROLLUP/CUBE：片段 `"GROUP BY ROLLUP("`（SS/PG/OR）、`"WITH ROLLUP"`（MY）、`"GROUP BY CUBE("`、`"GROUPING SETS ("`；SQLite 三种全否决、MySQL 部分 ROLLUP 否决（69-GroupingElementTests.cs，无整句 Golden）。
- 数组形分组键一组完整 Golden（25-GroupBySlotRenderingTests.cs:43-65）。

---

## 12 子查询 / 派生表

### 12 逗号挂载派生表（五方言整句）
C#: `.WithSubQuery("lt", ()=>db.From<PpLotDetail>("p").GroupBy(p=>new object[]{p.LotNo}).Select(p=>new SubQueryTotal{LotNo=p.LotNo,Total=Sql.Sum(p.Qty)})).Where((t,lt)=>t.LotNo==lt.LotNo).Select((t,lt)=>new{t.Id,lt.Total})`
- SS `SELECT [t].[Id], [lt].[Total] FROM [dbo].[tiny] AS [t], (SELECT [p].[lot_no] AS [LotNo], SUM([p].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [p] GROUP BY [p].[lot_no]) AS [lt] WHERE [t].[lot_no] = [lt].[LotNo]`
- PG `SELECT "t"."Id", "lt"."Total" FROM "dbo"."tiny" AS "t", (SELECT "p"."lot_no" AS "LotNo", SUM("p"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "p" GROUP BY "p"."lot_no") AS "lt" WHERE "t"."lot_no" = "lt"."LotNo"`
- MY ``SELECT `t`.`Id`, `lt`.`Total` FROM `dbo`.`tiny` AS `t`, (SELECT `p`.`lot_no` AS `LotNo`, SUM(`p`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `p` GROUP BY `p`.`lot_no`) AS `lt` WHERE `t`.`lot_no` = `lt`.`LotNo` ``
- OR `SELECT "t"."Id", "lt"."Total" FROM "dbo"."tiny" "t", (SELECT "p"."lot_no" AS "LotNo", SUM("p"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" "p" GROUP BY "p"."lot_no") "lt" WHERE "t"."lot_no" = "lt"."LotNo"`
- LT `SELECT "t"."Id", "lt"."Total" FROM "dbo"."tiny" AS "t", (SELECT "p"."lot_no" AS "LotNo", SUM("p"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "p" GROUP BY "p"."lot_no") AS "lt" WHERE "t"."lot_no" = "lt"."LotNo"`
出处: CrossDialect/09-SubQueryRenderingTests.cs:37-65

### 12 LEFT JOIN 挂载派生表（五方言整句）
同上，把 `, (` 换 `LEFT JOIN (`，`WHERE` 换 `ON`，SQL 见 CrossDialect/09-SubQueryRenderingTests.cs:67-95。

### 12 相关派生表默认 CROSS（四方言 + SQLite 否决）
- SS `... FROM [dbo].[tiny] AS [t] CROSS APPLY (SELECT ... WHERE [p].[lot_no] = [t].[lot_no]) AS [lt]`
- PG `... FROM "dbo"."tiny" AS "t" CROSS JOIN LATERAL (SELECT ...) AS "lt"`
- MY ``... FROM `dbo`.`tiny` AS `t` INNER JOIN LATERAL (SELECT ...) AS `lt` ``
- OR `... FROM "dbo"."tiny" "t" CROSS APPLY (SELECT ...) "lt"`
- LT 构建期否决（报文含 `LATERAL`/`SupportsApply`/`SupportsLateral`，未断言 Feature）
出处: CrossDialect/19-SubQueryOuterArityTests.cs:59-139

---

## 13 CTE / 递归 CTE

### 13 递归边界 UNION（PG/MY/LT 渲染，SS/OR 否决）
C#: `ctes["tree"].Body=Anchor; ctes["tree"].Union(RecursiveOnce); db.From<CteTreeRow>(ctes["tree","x"])`
- PG `WITH RECURSIVE "tree" AS (SELECT "m"."Id", "m"."lot_no" AS "LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "m" UNION SELECT "c"."Id", "t"."LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "c" INNER JOIN "tree" AS "t" ON "c"."Id" = "t"."Id") SELECT "x"."Id", "x"."LotNo" FROM "tree" AS "x"`
- MY ``WITH RECURSIVE `tree` AS (SELECT `m`.`Id`, `m`.`lot_no` AS `LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `m` UNION SELECT `c`.`Id`, `t`.`LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `c` INNER JOIN `tree` AS `t` ON `c`.`Id` = `t`.`Id`) SELECT `x`.`Id`, `x`.`LotNo` FROM `tree` AS `x` ``
- LT `WITH RECURSIVE "tree" AS (SELECT "m"."Id", "m"."lot_no" AS "LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "m" UNION SELECT "c"."Id", "t"."LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "c" INNER JOIN "tree" AS "t" ON "c"."Id" = "t"."Id") SELECT "x"."Id", "x"."LotNo" FROM "tree" AS "x"`
- SS / OR 构建期否决 `Feature="CTE 递归边界算子"`
出处: CrossDialect/29-RecursiveCteShapeTests.cs:102-148
点评: 边界用去重 UNION：SS/Oracle 要求 UNION ALL，PG/MY/LT 合法。

### 13 RECURSIVE 关键字（前缀断言）
PG/MY `StartsWith("WITH RECURSIVE")`；SS `StartsWith("WITH [bom_tree]")` + 不含 RECURSIVE；OR `StartsWith("WITH \"bom_tree\"")` + 不含 RECURSIVE；LT ⚠无前缀断言。出处: CrossDialect/10-CteRenderingTests.cs:188-262。

### 13 WithMaxRecursion（仅 SS 渲染 hint）
- SS `Assert.Contains("OPTION (MAXRECURSION 500)", sql)` 且结尾（0 值 `OPTION (MAXRECURSION 0)`；32767 见 :315-321）
- PG/OR/LT `DoesNotContain("OPTION", sql)`（无上限⇒无操作）
- MY 构建期否决 `Feature="CTE 递归深度上限"`，报文含 `cte_max_recursion_depth`/`SET SESSION`/`1000`
出处: CrossDialect/73-MaxRecursionRenderingTests.cs:118-127, 251-283

### 13 守卫（Feature 断言，无 SQL）
多递归成员：SS/MY/LT 合法，PG/OR 否决 `Feature="CTE 递归成员个数"`（29 号 :295-351）。列对齐/锚点/自引用次数（R0/R1/R3）：10 号 :236-250,316-373、29 号。

---

## 14 窗口函数

### 14 RowNumber（五方言整句）
C#: `db.From<WinSale>("s").Select(x=>new{Rn=Sql.Window.RowNumber(x.CustomerId,x.Amount.Desc())})`
- SS `SELECT ROW_NUMBER() OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[amount] DESC) AS [Rn] FROM [dbo].[t_sale] AS [s]`
- PG `SELECT ROW_NUMBER() OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."amount" DESC) AS "Rn" FROM "dbo"."t_sale" AS "s"`
- MY ``SELECT ROW_NUMBER() OVER (PARTITION BY `s`.`customer_id` ORDER BY `s`.`amount` DESC) AS `Rn` FROM `dbo`.`t_sale` AS `s` ``
- OR `SELECT ROW_NUMBER() OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."amount" DESC) AS "Rn" FROM "dbo"."t_sale" "s"`
- LT `SELECT ROW_NUMBER() OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."amount" DESC) AS "Rn" FROM "dbo"."t_sale" AS "s"`
出处: CrossDialect/09-WindowRenderingTests.cs:65-92

### 14 累计求和带 frame（五方言整句）
- SS `SELECT SUM([s].[amount]) OVER (PARTITION BY [s].[customer_id] ORDER BY [s].[created_at] ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS [Cum] FROM [dbo].[t_sale] AS [s]`
- PG `SELECT SUM("s"."amount") OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."created_at" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS "Cum" FROM "dbo"."t_sale" AS "s"`
- MY ``SELECT SUM(`s`.`amount`) OVER (PARTITION BY `s`.`customer_id` ORDER BY `s`.`created_at` ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS `Cum` FROM `dbo`.`t_sale` AS `s` ``
- OR `SELECT SUM("s"."amount") OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."created_at" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS "Cum" FROM "dbo"."t_sale" "s"`
- LT `SELECT SUM("s"."amount") OVER (PARTITION BY "s"."customer_id" ORDER BY "s"."created_at" ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS "Cum" FROM "dbo"."t_sale" AS "s"`
出处: CrossDialect/09-WindowRenderingTests.cs:94-125

### 14 PercentRank/CumeDist（Oracle 专属 CAST，片段断言）
OR `"CAST(PERCENT_RANK() OVER ("` + `") AS BINARY_DOUBLE)"`；SS/PG/MY/LT 无 CAST（:80-117）。出处: CrossDialect/72-WindowDistributionRenderingTests.cs。

---

## 15 Insert / 16 Update-Delete / 17 Upsert / 18 Truncate / 19 Output / 20 Bulk

### 15 批量 Insert（SS/OR 整句）
C#: `db.InsertInto<PpLotDetail>().Columns(p=>new{p.LotNo,p.Seq}).Values(new[]{new PpLotDetail{LotNo="A",Seq=1},new PpLotDetail{LotNo="B",Seq=2}})`
- SS `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Seq]) VALUES (@p0, @p1), (@p2, @p3)`
- OR `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") SELECT :p0, :p1 FROM dual UNION ALL SELECT :p2, :p3 FROM dual`
- SS（不写列，排除自增）`INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Barcode], [Seq], [qty], [created_at]) VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)`
- OR（单行）`INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (:p0, :p1)`
- PG/MY/LT ⚠无 Golden（该链无整句断言）
出处: CrossDialect/06-BulkRenderingTests.cs:32-36,53-55,75-78,98-101; Core.Tests/BulkOperationTests.cs:45-48（TestDialect `INSERT INTO "dbo"."t_order" ("lot_no", "qty") VALUES (@p0, @p1), (@p2, @p3)`）

### 15 ValuesRaw Now() 翻译（片段）
SS `SYSDATETIME()` / PG `LOCALTIMESTAMP` / MY `NOW(3)` / OR `LOCALTIMESTAMP` / LT `strftime(`（60-InsertValuesRawTests.cs:43-130）；DEFAULT 四家 `Contains("DEFAULT")`、LT 否决 `Feature="INSERT DEFAULT"`；嵌套 DEFAULT 五家否决 `Feature="DEFAULT"`。

### 15 From × Values 互斥 / 自增列守卫（无 SQL）
`.From(q)` 与 `.Values(row)` 互斥 → `InvalidOperationException` 含 "From"（36-InsertFromMutualExclusionTests.cs:35-66）；显式列含自增列 → 五方言 `NotSupportedException` 含 "自增列"/"IDENTITY_INSERT"（38-InsertIdentityGuardTests.cs:55-92）。

### 16 单表 Update（五方言整句）
C#: `db.Update<TinyProbe>(db.Table("tiny_202601")).Set(x=>x.LotNo,"L1").Where(x=>x.Id==1)`
- SS `UPDATE [dbo].[tiny_202601] SET [lot_no] = @p0 WHERE [Id] = @p1`
- PG `UPDATE "dbo"."tiny_202601" SET "lot_no" = @p0 WHERE "Id" = @p1`
- MY ``UPDATE \`dbo\`.\`tiny_202601\` SET \`lot_no\` = @p0 WHERE \`Id\` = @p1``
- OR `UPDATE "dbo"."tiny_202601" SET "lot_no" = :p0 WHERE "Id" = :p1`
- LT `UPDATE "dbo"."tiny_202601" SET "lot_no" = @p0 WHERE "Id" = @p1`
出处: CrossDialect/36-TableOverrideRenderingTests.cs:105-121

### 16 DELETE 按主键（TestDialect）
`DELETE FROM "dbo"."t_order" WHERE "Id" IN (@p0, @p1, @p2)`（Core.Tests/BulkOperationTests.cs:269-282）；五方言 ⚠无 Golden。

### 16 多表 UPDATE（逐方言整句 + 否决）
C#: `db.From<DmlOrderProbe,DmlDetailProbe>("o","d").InnerJoin<...>((o,d)=>o.Id==d.OrderId).Update<DmlOrderProbe>().AllowAllRows().Set(o=>o.Status,"Refunded").Where<...>((o,d)=>d.Qty==0)`
- SS `UPDATE [o] SET [o].[status] = @p0 FROM [dbo].[t_order] AS [o] INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id] WHERE [d].[qty] = @p1`
- PG `UPDATE "dbo"."t_order" AS "o" SET "status" = @p0 FROM "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p1 AND "o"."Id" = "d"."order_id"`
- MY ``UPDATE \`dbo\`.\`t_order\` AS \`o\` INNER JOIN \`dbo\`.\`t_detail\` AS \`d\` ON \`o\`.\`Id\` = \`d\`.\`order_id\` SET \`o\`.\`status\` = @p0 WHERE \`d\`.\`qty\` = @p1``
- LT `UPDATE "dbo"."t_order" AS "o" SET "status" = @p0 FROM "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p1 AND "o"."Id" = "d"."order_id"`
- OR 构建期否决 `Feature="多表 UPDATE"`
出处: CrossDialect/07-MultiTableDmlRenderingTests.cs:37-42,86-90,134-139,182-186

### 16 多表 DELETE（逐方言整句 + 否决）
- SS `DELETE [o] FROM [dbo].[t_order] AS [o] INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id] WHERE [d].[qty] = @p0`
- PG `DELETE FROM "dbo"."t_order" AS "o" USING "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p0 AND "o"."Id" = "d"."order_id"`
- MY ``DELETE \`o\` FROM \`dbo\`.\`t_order\` AS \`o\` INNER JOIN \`dbo\`.\`t_detail\` AS \`d\` ON \`o\`.\`Id\` = \`d\`.\`order_id\` WHERE \`d\`.\`qty\` = @p0``
- LT / OR 构建期否决 `Feature="多表 DELETE"`
出处: CrossDialect/07-MultiTableDmlRenderingTests.cs:60-64,108-112,157-161,190-260

### 16 无 WHERE 守卫
`Feature="UPDATE 无 Where"` / `"DELETE 无 Where"`，零 SQL 下发；逃生口 `AllowAllRows()`。出处: Core.Tests/DmlRowScopeGuardTests.cs:37-172。

### 17 Upsert 基础形态（五方言整句）
C#: `db.Upsert<UpsertProbe>().Values(new UpsertProbe{LotNo="A",Seq=1,Qty=5m,Remark="r"})`
- SS `MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target] USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark]) ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq] WHEN MATCHED THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark] WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);`
- OR `MERGE INTO "dbo"."tb_UpsertProbe" "target" USING (SELECT :p0 AS "lot_no", :p1 AS "Seq", :p2 AS "qty", :p3 AS "remark" FROM dual) "source" ON ("target"."lot_no" = "source"."lot_no" AND "target"."Seq" = "source"."Seq") WHEN MATCHED THEN UPDATE SET "qty" = "source"."qty", "remark" = "source"."remark" WHEN NOT MATCHED THEN INSERT ("lot_no", "Seq", "qty", "remark") VALUES ("source"."lot_no", "source"."Seq", "source"."qty", "source"."remark")`
- PG `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO UPDATE SET "qty" = EXCLUDED."qty", "remark" = EXCLUDED."remark"`
- MY ``INSERT INTO \`dbo\`.\`tb_UpsertProbe\` (\`lot_no\`, \`Seq\`, \`qty\`, \`remark\`) VALUES (@p0, @p1, @p2, @p3) AS \`new\` ON DUPLICATE KEY UPDATE \`qty\` = \`new\`.\`qty\`, \`remark\` = \`new\`.\`remark` ``
- LT `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO UPDATE SET "qty" = EXCLUDED."qty", "remark" = EXCLUDED."remark"`
出处: CrossDialect/34-UpsertRenderingTests.cs:37-43,162-169,211-214,253-256,298-301

### 17 DoNothing（CONFLICT DO NOTHING / MERGE 只 INSERT）
- SS `MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target] USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark]) ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq] WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);`
- PG `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO NOTHING`
- OR `MERGE INTO "dbo"."tb_UpsertProbe" "target" USING (SELECT :p0 AS "lot_no", :p1 AS "Seq", :p2 AS "qty", :p3 AS "remark" FROM dual) "source" ON ("target"."lot_no" = "source"."lot_no" AND "target"."Seq" = "source"."Seq") WHEN NOT MATCHED THEN INSERT ("lot_no", "Seq", "qty", "remark") VALUES ("source"."lot_no", "source"."Seq", "source"."qty", "source"."remark")`
- MY ``INSERT INTO \`dbo\`.\`tb_UpsertProbe\` (\`lot_no\`, \`Seq\`, \`qty\`, \`remark\`) VALUES (@p0, @p1, @p2, @p3) AS \`new\` ON DUPLICATE KEY UPDATE \`lot_no\` = \`dbo\`.\`tb_UpsertProbe\`.\`lot_no` ``（无 DO NOTHING，退化为冲突键=自身）
- LT `Contains("ON CONFLICT (\"lot_no\", \"Seq\") DO NOTHING")`（片段，无整句）
出处: CrossDialect/34-UpsertRenderingTests.cs:572-679（SS/PG :572-611、OR :632-647、MY :661-679 三条 Assert.Equal 整句）；LT :613-620 仅片段。

### 17 OnlyUpdateWhenChanged（SS/OR 整句 + PG/LT 片段，MY 否决）
- SS `MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target] USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark]) ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq] WHEN MATCHED AND (([source].[qty] <> [target].[qty] OR ([source].[qty] IS NULL AND [target].[qty] IS NOT NULL) OR ([source].[qty] IS NOT NULL AND [target].[qty] IS NULL)) OR ([source].[remark] <> [target].[remark] OR ([source].[remark] IS NULL AND [target].[remark] IS NOT NULL) OR ([source].[remark] IS NOT NULL AND [target].[remark] IS NULL))) THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark] WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);`（:87-94）
- OR `MERGE INTO "dbo"."tb_UpsertProbe" "target" USING (SELECT :p0 AS "lot_no", :p1 AS "Seq", :p2 AS "qty", :p3 AS "remark" FROM dual) "source" ON ("target"."lot_no" = "source"."lot_no" AND "target"."Seq" = "source"."Seq") WHEN MATCHED THEN UPDATE SET "qty" = "source"."qty", "remark" = "source"."remark" WHERE ("source"."qty" <> "target"."qty" OR ("source"."qty" IS NULL AND "target"."qty" IS NOT NULL) OR ("source"."qty" IS NOT NULL AND "target"."qty" IS NULL)) OR ("source"."remark" <> "target"."remark" OR ("source"."remark" IS NULL AND "target"."remark" IS NOT NULL) OR ("source"."remark" IS NOT NULL AND "target"."remark" IS NULL)) WHEN NOT MATCHED THEN INSERT ("lot_no", "Seq", "qty", "remark") VALUES ("source"."lot_no", "source"."Seq", "source"."qty", "source"."remark")`（:186-193）
- PG `... ON CONFLICT (...) DO UPDATE SET ... WHERE ((EXCLUDED."qty") IS DISTINCT FROM "dbo"."tb_UpsertProbe"."qty" OR (EXCLUDED."remark") IS DISTINCT FROM "dbo"."tb_UpsertProbe"."remark")`（片段）
- LT `... ON CONFLICT (...) DO UPDATE SET ... WHERE ((EXCLUDED."qty") IS NOT "qty" OR (EXCLUDED."remark") IS NOT "remark")`（片段）
- MY 构建期否决 + Fallback 标记 `WasFallback`
出处: CrossDialect/34-UpsertRenderingTests.cs:87-94（SS 整句）、:186-193（OR 整句）、:218-237,305-324,419-433（PG/LT 片段、MY 否决）。

### 17 分批/守卫
分批：`Assert.Equal(522, rows)` + `expectedRows*8` 参数（35-UpsertBatchLimitTests.cs:90-109）；OUTPUT：MY/OR 否决、PG/LT 旧值投影否决（37 号 :39-56,129-147）；Columns：冲突键不在插入列、含自增列否决（63 号 :28-83）。均 ⚠无整句 Golden。

### 18 Truncate（带 schema）
- SS `TRUNCATE TABLE [dbo].[tiny]`（无 schema `TRUNCATE TABLE [tiny]`）
- MY ``TRUNCATE TABLE \`dbo\`.\`tiny\``（折叠 ``TRUNCATE TABLE \`dbo_tiny\` ``）
- PG `TRUNCATE TABLE "dbo"."tiny"`（重置自增 `TRUNCATE TABLE "dbo"."tiny" RESTART IDENTITY`）
- OR `TRUNCATE TABLE "dbo"."tiny"`（折叠 `TRUNCATE TABLE "dbo_tiny"`）
- LT 构建期否决 `Feature="TRUNCATE"`，报文含 "Delete"
出处: Truncate/TruncateTests.cs:24-92。守卫：OR Restart 否决、SS/MY Preserve 否决、MY/OR 事务内否决、PG Restart→true/Preserve→false（:96-205）。

### 19 Output（SS/PG/LT 片段 + TestDialect 整句）
- SS `OUTPUT inserted.[Id]`（Insert）/`OUTPUT deleted.[Id]`（Delete），位置在 VALUES/WHERE 之前
- PG `EndsWith(" RETURNING \"Id\"")`，位置在整句最后
- LT 位置 `VALUES … RETURNING` / `WHERE … RETURNING`
- MY / OR 构建期否决 `Feature="OUTPUT"`
出处: CrossDialect/05-OutputRenderingTests.cs:61-335（`.Values(...)` 链均片段/位置断言，整句 ⚠无 Golden）
`.DefaultValues().Output(o => new { o.Id })` 五方言真方言整句（与上面 `.Values` 链是不同入口，这里整句确实有）：
- SS `INSERT INTO [dbo].[t_order] OUTPUT inserted.[Id] AS [Id] DEFAULT VALUES`（OUTPUT 在 DEFAULT VALUES 之前）
- PG `INSERT INTO "dbo"."t_order" DEFAULT VALUES RETURNING "Id" AS "Id"`
- LT `INSERT INTO "dbo"."t_order" DEFAULT VALUES RETURNING "Id" AS "Id"`
- MY / OR 构建期否决
出处: CrossDialect/44-DefaultValueTests.cs:233-247（`DefaultValues_带输出子句时语序正确`，:246 Assert.Equal，方言经 ByName 取得真方言非 TestDialect）。
TestDialect 整句：Insert `INSERT INTO "dbo"."t_order" ("lot_no", "qty", "status") OUTPUT inserted.Id VALUES (@p0, @p1, @p2)`；Update `UPDATE "dbo"."t_order" SET "status" = @p0 OUTPUT inserted.status AS New, deleted.status AS Old WHERE "Id" = @p1`；Delete `DELETE FROM "dbo"."t_order" OUTPUT deleted.Id WHERE "status" = @p0`（Core.Tests/OutputTests.cs:29-94）

### 20 Bulk（通道/策略）
- 批量 Insert 同 15 段（06-BulkRenderingTests.cs 仅 SS/OR 整句）
- TestDialect: Insert/Delete 整句见 15/16 段；Update 同值 `Contains("SET \"status\" = @p0")` + `Contains("WHERE \"Id\" IN (@p1, @p2, @p3)")`（Core.Tests/BulkOperationTests.cs:160-164）
- **L3 落目标 SQL（真方言钩子 `IUpdateDeleteBulkDialect`，四方言整句，不是替身）**：
  - 批量 Update：SS `UPDATE [dbo].[tiny] SET [lot_no] = [s].[lot_no] FROM [#t] AS [s] WHERE [dbo].[tiny].[Id] = [s].[Id]`（:84-87）；PG `UPDATE "dbo"."tiny" AS "t" SET "lot_no" = "s"."lot_no" FROM "t" AS "s" WHERE "t"."Id" = "s"."Id"`（:96-99）；MY ``UPDATE `dbo`.`tiny` AS `t` INNER JOIN `t` AS `s` ON `t`.`Id` = `s`.`Id` SET `t`.`lot_no` = `s`.`lot_no` ``（:108-111）；OR `MERGE INTO "dbo"."tiny" "t" USING "t" "s" ON ("t"."Id" = "s"."Id") WHEN MATCHED THEN UPDATE SET "t"."lot_no" = "s"."lot_no"`（:120-123）
  - 批量 Delete：SS `DELETE [t] FROM [dbo].[tiny] AS [t] INNER JOIN [#t] AS [s] ON [t].[Id] = [s].[Id]`（:134-136）；PG `DELETE FROM "dbo"."tiny" AS "t" USING "t" AS "s" WHERE "t"."Id" = "s"."Id"`（:145-147）；MY ``DELETE FROM `dbo`.`tiny` WHERE `Id` IN (SELECT `Id` FROM `t`)``（:156-158）；OR `DELETE FROM "dbo"."tiny" WHERE "Id" IN (SELECT "Id" FROM "t")`（:167-169）
  - LT 无：该文件没有 SqliteDialect 用例。
  - 出处: CrossDialect/35-UpdateDeleteBulkRenderingTests.cs:84-169（`Assert.Equal`，方言钩子直调）。注意这是 L3 staging 落目标 SQL，SQL 文本里出现的是暂存表名，不是 `.Values(rows)` 的多值写。
- L2/L3 策略裁决：SQL 文本为测试替身 `new RenderedSql("UPDATE [staging]", ...)`，不代表真实方言（DmlBulkStrategyTests.cs:74-261）——这与上面 35 号文件的真方言钩子断言是两回事，不要混。
- ExecuteBulk：片段 `Contains("INSERT INTO")`/`Contains("VALUES")`（BulkInsert/ExecuteBulkTests.cs:26-238）
- V71 起独立 BulkInsert 入口已删除，统一走 `InsertInto<T>().Values(IEnumerable<T>)`。

---

## 21 函数全景 / 22 日期 / 23 极值 / 24 CASE-Cast-Raw / 25 值转换

### 21 Length（五方言整句）
C#: `.Where(x=>Sql.Func.Length(x.LotNo)>5)`
- SS `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE (LEN([lot_no] + '|') - 1) > @p0`
- PG `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > @p0`
- MY ``SELECT \`Id\`, \`lot_no\` FROM \`dbo\`.\`tiny\` WHERE CHAR_LENGTH(\`lot_no\`) > @p0``
- OR `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > :p0`
- LT `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > @p0`
出处: CrossDialect/03-CrossDialectFunctionTests.cs:48-59
点评: SS 的 LEN 不数尾随空格故用哨兵；MY 的 LENGTH 按字节计故用 CHAR_LENGTH。

### 21 Concat（NULL 当空串，五方言整句）
- SS `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE CONCAT([lot_no], @p0) = @p1`
- PG `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE CONCAT("lot_no", @p0) = @p1`
- MY ``SELECT \`Id\`, \`lot_no\` FROM \`dbo\`.\`tiny\` WHERE CONCAT_WS('', \`lot_no\`, @p0) = @p1``
- OR `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE CONCAT("lot_no", :p0) = :p1`
- LT `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE (IFNULL("lot_no", '') || IFNULL(@p0, '')) = @p1`
出处: CrossDialect/03-CrossDialectFunctionTests.cs:96-107

### 21 Between（五方言整句）
- SS `SELECT [Id] FROM [dbo].[f] WHERE [amt] BETWEEN @p0 AND @p1`
- PG `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN @p0 AND @p1`
- MY ``SELECT \`Id\` FROM \`dbo\`.\`f\` WHERE \`amt\` BETWEEN @p0 AND @p1``
- OR `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN :p0 AND :p1`
- LT `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN @p0 AND @p1`
出处: CrossDialect/59-BetweenGoldenTests.cs:47-70

### 21 ExactEquals（五方言整句）
- SS `SELECT [Id] FROM [dbo].[e] WHERE [s] COLLATE Latin1_General_BIN2 = @p0 COLLATE Latin1_General_BIN2 AND DATALENGTH([s]) = DATALENGTH(@p0)`
- PG `SELECT "Id" FROM "dbo"."e" WHERE "s" = @p0`
- MY ``SELECT \`Id\` FROM \`dbo\`.\`e\` WHERE BINARY \`s\` = BINARY @p0``
- OR `SELECT "Id" FROM "dbo"."e" WHERE "s" = :p0`
- LT `SELECT "Id" FROM "dbo"."e" WHERE "s" = @p0`
出处: CrossDialect/56-ExactStringEqualsTests.cs:75-87
点评: T-SQL `=` 恒忽略尾随空格，COLLATE 之外还须 DATALENGTH。

### 21 取模 `%` 运算符（五方言 `Assert.Contains` 片段，非整句）
C#: `db.From<PpLotDetail>("o").Select(x => new { M = x.Qty % 3 }).ToRendered().Sql`
- SS `[o].[qty] % @p0 AS [M]`（:94）
- PG `"o"."qty" % @p0 AS "M"`（:95）
- MY `` `o`.`qty` % @p0 AS `M` ``（:96）
- OR `"o"."qty" - :p0 * TRUNC("o"."qty" / :p0) AS "M"`（:97，Oracle 无 `%`，展开成 TRUNC 式）
- LT `"o"."qty" % @p0 AS "M"`（:98）
（以上五条即测试 InlineData 的逐字 `expected` 串，含投影别名 `AS [M]` / `AS "M"`。）
出处: CrossDialect/33-ModuloRenderingTests.cs:93-106（`取模_五方言直译`，每条 `Assert.Contains(expected, sql)` 片段断言）。
括号/结合性片段（OR 展开式顶层是减法，作 `+`/`-`/`*` 右操作数必须加括号）：
- OR `("o"."qty" + :p0) - :p1 * TRUNC(("o"."qty" + :p0) / :p1)`（左子式 :143）
- OR `"o"."qty" - ("o"."qty" + :p0) * TRUNC("o"."qty" / ("o"."qty" + :p0))`（右子式 :154）
- OR `("o"."qty" - :p0 * TRUNC("o"."qty" / :p0)) * :p1`（与乘同级 :180）
- OR `"o"."qty" + ("o"."qty" - :p0 * TRUNC("o"."qty" / :p0))`（作加法右操作数 :192）
- OR `WHERE "o"."Seq" - :p0 * TRUNC("o"."Seq" / :p0) = :p1`（作比较左操作数不加多余括号 :216）
`Sql.Func.Mod(x.Qty, 3m)` 是**另一条路径**（原生函数映射，非 `%` 运算符）：SS `([o].[qty] % @p0)` / PG `MOD("o"."qty", @p0)` / MY ``MOD(`o`.`qty`, @p0)`` / OR `MOD("o"."qty", :p0)` / LT `([o].[qty] % @p0)`（:252-265）。Oracle 上二者 SQL 与语义都不同（`%` 走 C# TRUNC 语义、`Sql.Func.Mod` 走库原生 FLOOR 语义）。
点评: Oracle 用 `MOD` 会朝 −∞ 取整、符号随除数，`MOD(-15,4)=1`；C# `%` 朝 0 取整、符号随被除数，`-15%4=-3`，只在负数分岔。真库语义由 `RealDb.Tests/06-Functions/15-ModuloValueTests.cs` 五引擎 × 2 条钉住（四符号组合）。

### 21 NullIf（五方言同形 `NULLIF(a,b)`，函数级片段断言）
- 五家渲染器均断言 `Assert.Equal("NULLIF(a, b)", F(SqlFunction.NullIf, "a", "b"))`：
  `SqlServer/SqlServerFunctionTests.cs:44`、`PostgreSql/PostgreSqlFunctionTests.cs:39`、`MySql/MySqlFunctionTests.cs:38`、`Oracle/OracleFunctionTests.cs:39`、`Sqlite/SqliteFunctionTests.cs:39`。
- 这是**函数级映射断言**（给定 `SqlFunction.NullIf` 节点渲染成什么），非整句 SQL；用户门面 `Sql.Func.NullIf(a,b)` 的表达式树翻译另有真库用例。
- 真库门面验证：`RealDb.Tests/06-Functions/18-FuncFacadeNullIfTests.cs`（五引擎），投影位 `:43` `Masked = Sql.Func.NullIf(p.LastName, "Adams")` 相等为 NULL / 不等原值；谓词位 `:75` `Where(p => Sql.Func.NullIf(p.LastName, "Adams") == null)` 与 `==` 结果集一致。
出处: 上列五个 `*FunctionTests.cs` + `RealDb.Tests/06-Functions/18-FuncFacadeNullIfTests.cs:30-85`。

### 21 其他函数映射（逐字定位）
- Substring 五方言整句：03 号 :63-74；加号拼接 :114-125；COALESCE 五库同形 :185-195。
- Cast 关键词：SS `CAST([amt] AS INT)` / PG `CAST("amt" AS INTEGER)` / MY ``CAST(\`amt\` AS SIGNED)`` / OR `CAST("amt" AS NUMBER(10))` / LT `CAST("amt" AS INTEGER)`（04-FunctionGapTests.cs:167-207）。
- 比较标记 `Gt/Gte/Lt/Lte`：仅片段 `> @p0`/`>= `/`< `/`<= `（70 号 :65-139）。
- 子串下标：start=0 五方言否决、负数仅 SS/OR、length=0 仅 SS/MY（66 号 :46-140）。
- DbType 映射：参数元数据断言，无 SQL（57 号 :198-510）。

### 22 日期（函数映射片段，非整句）
- DateAdd(Day): SS `DATEADD(day, @p0, [created_at])` / PG `("created_at" + (@p0 * INTERVAL '1 day'))` / MY ``DATE_ADD(\`created_at\`, INTERVAL @p0 DAY)`` / OR `("created_at" + :p0)` / LT `datetime("created_at", @p0 || ' day')`（04-FunctionGapTests.cs:326-352）
- DateAdd(Month): SS `DATEADD(month, @p0, [created_at])` / PG `INTERVAL '1 month'` / MY `INTERVAL @p0 MONTH` / OR `ADD_MONTHS("created_at", :p0)` / LT `@p0 || ' month'`（:340-352）
- DateDiff(Second): SS `(CAST(DATEDIFF(day, [created_at], [created_at]) AS bigint) * 86400` / PG `TRUNC(EXTRACT(EPOCH FROM (...)))` / MY ``TIMESTAMPDIFF(SECOND, \`created_at\`, \`created_at\`)`` / OR `TRUNC(EXTRACT(DAY FROM (CAST("created_at" AS TIMESTAMP)` / LT `julianday("created_at") - julianday("created_at")`（:354-369）
- DateTrunc(Day): SS `CAST([created_at] AS DATE)` / PG `date_trunc('day', "created_at")` / MY ``DATE(\`created_at\`)`` / OR `TRUNC("created_at")` / LT `date("created_at")`（:477-490）
- DatePart(Year): SS `YEAR([created_at])` / PG `EXTRACT(year FROM "created_at")` / MY ``YEAR(\`created_at\`)`` / OR `EXTRACT(YEAR FROM "created_at")` / LT `CAST(strftime('%Y', "created_at") AS INTEGER)`（:462-475）
- EoMonth（单方言占位实参 a）: SS `EOMONTH(a)` / PG `(date_trunc('month', a) + INTERVAL '1 month' - INTERVAL '1 day')` / MY `LAST_DAY(a)` / OR `TRUNC(LAST_DAY(a))` / LT `date(a, 'start of month', '+1 month', '-1 day')`（各 *FunctionTests.cs）
- ⚠ 语义正确性主要靠真库用例（RealDb.Tests/06-Functions/02/05/07），无渲染整句。

### 23 极值 Greatest（五方言整句）
- SS `SELECT (CASE WHEN [Id] IS NULL OR @p0 IS NULL THEN NULL WHEN [Id] >= @p0 THEN [Id] ELSE @p0 END) AS [V] FROM [dbo].[tiny]`
- PG `SELECT (CASE WHEN "Id" IS NULL OR @p0 IS NULL THEN NULL ELSE GREATEST("Id", @p0) END) AS "V" FROM "dbo"."tiny"`
- MY ``SELECT GREATEST(\`Id\`, @p0) AS \`V\` FROM \`dbo\`.\`tiny\` ``
- OR `SELECT GREATEST("Id", :p0) AS "V" FROM "dbo"."tiny"`
- LT `SELECT max("Id", @p0) AS "V" FROM "dbo"."tiny"`
出处: CrossDialect/67-ExtremumTests.cs:49-67

### 23 极值 Least 三实参（五方言整句）
- SS `SELECT (CASE WHEN [Id] IS NULL OR @p0 IS NULL OR @p1 IS NULL THEN NULL WHEN [Id] <= @p0 AND [Id] <= @p1 THEN [Id] WHEN @p0 <= @p1 THEN @p0 ELSE @p1 END) AS [V] FROM [dbo].[tiny]`
- PG `SELECT (CASE WHEN "Id" IS NULL OR @p0 IS NULL OR @p1 IS NULL THEN NULL ELSE LEAST("Id", @p0, @p1) END) AS "V" FROM "dbo"."tiny"`
- MY ``SELECT LEAST(\`Id\`, @p0, @p1) AS \`V\` FROM \`dbo\`.\`tiny\` ``
- OR `SELECT LEAST("Id", :p0, :p1) AS "V" FROM "dbo"."tiny"`
- LT `SELECT min("Id", @p0, @p1) AS "V" FROM "dbo"."tiny"`
出处: CrossDialect/67-ExtremumTests.cs:69-87
点评: 语义固定 SQL 标准（任一 NULL ⇒ NULL）；SS 基线 2012 无原生故用比较链，PG 原生忽略 NULL 故补守卫。Raw 实参构建期否决（重复求值）。

### 24 CASE 简单式（五方言整句）
- SS `SELECT CASE [p].[lot_no] WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]`
- PG `SELECT CASE "p"."lot_no" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" AS "p"`
- MY ``SELECT CASE \`p\`.\`lot_no\` WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS \`Level\` FROM \`dbo\`.\`tb_PP_Lotdetail\` AS \`p\` ``
- OR `SELECT CASE "p"."lot_no" WHEN :p0 THEN :p1 WHEN :p2 THEN :p3 ELSE :p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" "p"`
- LT `SELECT CASE "p"."lot_no" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" AS "p"`
出处: CrossDialect/27-CaseDualFormRenderingTests.cs:41-68；搜索式 :71-98；混用否决 :203-228

### 24 CASE THEN 位标量子查询（分页模板，五方言整句）
- SS `SELECT CASE WHEN [p].[Seq] > @p0 THEN (SELECT TOP (1) [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p1 ORDER BY [inner].[Seq] DESC) ELSE @p2 END AS [LatestQty] FROM [dbo].[tb_PP_Lotdetail] AS [p]`
- PG `SELECT CASE WHEN "p"."Seq" > @p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" AS "inner" WHERE "inner"."Seq" > @p1 ORDER BY "inner"."Seq" DESC LIMIT 1) ELSE @p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" AS "p"`
- MY ``SELECT CASE WHEN \`p\`.\`Seq\` > @p0 THEN (SELECT \`inner\`.\`qty\` FROM \`dbo\`.\`tb_PP_Lotdetail\` AS \`inner\` WHERE \`inner\`.\`Seq\` > @p1 ORDER BY \`inner\`.\`Seq\` DESC LIMIT 1) ELSE @p2 END AS \`LatestQty\` FROM \`dbo\`.\`tb_PP_Lotdetail\` AS \`p\` ``
- OR `SELECT CASE WHEN "p"."Seq" > :p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" "inner" WHERE "inner"."Seq" > :p1 ORDER BY "inner"."Seq" DESC FETCH FIRST 1 ROWS ONLY) ELSE :p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" "p"`
- LT `SELECT CASE WHEN "p"."Seq" > @p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" AS "inner" WHERE "inner"."Seq" > @p1 ORDER BY "inner"."Seq" DESC LIMIT 1) ELSE @p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" AS "p"`
出处: CrossDialect/27-CaseDualFormRenderingTests.cs:106-141（逐字以源文件 112 行为准）

### 24 Sql.Raw 谓词位（原样落地，五方言整句）
C#: `.Where(x=>Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5"))`
- SS `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (dbo.Fn_Score(lot_no) > 5)`
- PG `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)`
- MY ``SELECT \`Id\`, \`lot_no\` AS \`LotNo\` FROM \`dbo\`.\`tiny\` WHERE (dbo.Fn_Score(lot_no) > 5)``
- OR `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)`
- LT `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)`
有参版 `@n` → OR `:n`，`@p0`→OR `:p0`（31-P82RawFragmentTests.cs:80-122）。
点评: Raw 片段原样落地、库不解析；`@pN` 与 `@name` 两个命名空间并存。

### 24 DEFAULT VALUES / SET DEFAULT（五方言三种形态）
- SS `INSERT INTO [dbo].[t_order] DEFAULT VALUES` / PG `INSERT INTO "dbo"."t_order" DEFAULT VALUES` / MY ``INSERT INTO \`dbo\`.\`t_order\` () VALUES ()`` / OR `INSERT INTO "dbo"."t_order" ("Id", "status") VALUES (DEFAULT, DEFAULT)` / LT `INSERT INTO "dbo"."t_order" DEFAULT VALUES`
- SET DEFAULT：SS/PG/MY/OR `UPDATE ... SET <col> = DEFAULT WHERE ...`；LT 否决 `Feature="SET DEFAULT"`
出处: CrossDialect/44-DefaultValueTests.cs:56-94,142-160
点评: MY 不认 DEFAULT VALUES 走空列清单；OR 两种省略列写法都语法错故逐列给 DEFAULT；LT 的 UPDATE 语法无 DEFAULT 位置。

### 24 空字符串值位（Oracle 否决，片段/报文）
OR 投影常量/COALESCE/Length/CASE/闭包变量/ValuesRaw 空串一律否决（报文含 "空字符串"/"NULL"）；其余四家投影空串只断言参数化值。⚠ 无渲染 SQL 文本断言（62-EmptyStringValueTests.cs:51-217）。

### 25 值转换器（真库行为，无渲染 SQL）
- 属性级声明往返：`Insert … Values(new VcProbe{Status=Active,Secret="abc",Amount=12.34m})` 后 `SELECT status` 得 `"A"`、`secret` 得 `"cba"`、`amount` 得 `1234`（RealDb.Tests/55-ValueConversion/01-CoreTests.cs:138-167）
- 查询常量转换：`Where(v=>v.Status==VcStatus.Active)` 命中 1 行（02-QueryAndWriteTests.cs:19-39）
- 原生批量通道否决：`ExecuteBulk(Strategy=ForceBulkCopy)` 含转换器列 → 抛且报文含 "ForceMultiRow"，表内 0 行（04-BulkChannelProbe.cs:38-73）
- 算术/聚合构建期拒绝：`Where(c=>c.Amount*2>3m)` → 报文含 "ValueConverter"（06-ConverterExpressionTests.cs:115-133）
- ⚠ 本目录全部为真库行为或纯逻辑守卫，无任何 ToRendered().Sql 断言——渲染 SQL 与无转换器时逐字相同。
