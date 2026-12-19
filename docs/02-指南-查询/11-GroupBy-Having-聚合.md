# 11 GroupBy / Having / 聚合

> **一句话契约**：`GroupBy` + `Having` + 聚合在五方言有整句 Golden；条件聚合用 `CASE` 等价实现而非 `FILTER`（设计取舍）；`GROUPING SETS` / `ROLLUP` / `CUBE` 在 SQLite 全否决、MySQL 仅部分 `ROLLUP`。

> 上一篇：[10 Distinct / Union / Intersect / Except](10-Distinct-Union-Intersect-Except.md)　｜　下一篇：[12 子查询与派生表](12-子查询与派生表.md)

## ① 一句话契约

分组键用 `GroupBy(x => new object[] { ... })` 声明，聚合标记（`Sql.Count()` / `Sql.Sum(...)` 等）在 `Select` 或 `Having` 里出现。无排序的 `StringAgg` 五方言有整句 Golden，只有函数名的差别；带排序的 `StringAgg` 差异在排序段的位置，SQLite 直接构建期否决。分组元素与条件聚合的高级形态在证据库里只有片段与守卫断言。

## ② C# 例子

分组聚合：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

string sql = db.From<PpLotDetail>("o")
    .GroupBy(x => new object[] { x.LotNo })
    .Select(x => new { Cnt = Sql.Count(), Total = Sql.Sum(x.Qty) })
    .ToRendered().Sql;
```

分组 + `Having`：

```csharp
string sql = db.From<PpLotDetail>("o")
    .GroupBy(x => new object[] { x.LotNo })
    .Having(x => Sql.Sum(x.Qty) > 100m)
    .Select(x => new { x.LotNo, Total = Sql.Sum(x.Qty) })
    .ToRendered().Sql;
```

`StringAgg`（无排序 / 带排序）：

```csharp
string noOrder = db.From<PpLotDetail>("o")
    .GroupBy(x => new object[] { x.LotNo })
    .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, ",") })
    .ToRendered().Sql;

// 带排序：SQLite 上这一句在构建期被否决
string withOrder = db.From<PpLotDetail>("o")
    .GroupBy(x => new object[] { x.LotNo })
    .Select(x => new { x.LotNo, Names = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq }) })
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

分组聚合（五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT COUNT(*) AS [Cnt], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]` |
| PostgreSQL | `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"` |
| MySQL | ``SELECT COUNT(*) AS `Cnt`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` `` |
| Oracle | `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no"` |
| SQLite | `SELECT COUNT(*) AS "Cnt", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"` |

分组 + `Having`（五方言整句齐，Oracle 参数 `:`）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[lot_no] AS [LotNo], SUM([o].[qty]) AS [Total] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no] HAVING SUM([o].[qty]) > @p0` |
| PostgreSQL | `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > @p0` |
| MySQL | ``SELECT `o`.`lot_no` AS `LotNo`, SUM(`o`.`qty`) AS `Total` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` HAVING SUM(`o`.`qty`) > @p0 `` |
| Oracle | `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > :p0` |
| SQLite | `SELECT "o"."lot_no" AS "LotNo", SUM("o"."qty") AS "Total" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no" HAVING SUM("o"."qty") > @p0` |

`StringAgg` 无排序（函数名三派，五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], ',') AS [Names] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]` |
| PostgreSQL | `SELECT "o"."lot_no" AS "LotNo", STRING_AGG("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"` |
| MySQL | ``SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` SEPARATOR ',') AS `Names` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` `` |
| Oracle | `SELECT "o"."lot_no" AS "LotNo", LISTAGG("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no"` |
| SQLite | `SELECT "o"."lot_no" AS "LotNo", GROUP_CONCAT("o"."Barcode", ',') AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"` |

`StringAgg` 带排序（`Sql.StringAgg(Barcode, "|", [Seq])`，SS / PG / MY / OR 四方言实测整句；LT 构建期否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[lot_no] AS [LotNo], STRING_AGG([o].[Barcode], '|') WITHIN GROUP (ORDER BY [o].[Seq]) AS [Names] FROM [dbo].[tb_PP_Lotdetail] AS [o] GROUP BY [o].[lot_no]` |
| PostgreSQL | `SELECT "o"."lot_no" AS "LotNo", STRING_AGG("o"."Barcode", '|' ORDER BY "o"."Seq") AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no"` |
| MySQL | ``SELECT `o`.`lot_no` AS `LotNo`, GROUP_CONCAT(`o`.`Barcode` ORDER BY `o`.`Seq` SEPARATOR '|') AS `Names` FROM `dbo`.`tb_PP_Lotdetail` AS `o` GROUP BY `o`.`lot_no` `` |
| Oracle | `SELECT "o"."lot_no" AS "LotNo", LISTAGG("o"."Barcode", '|') WITHIN GROUP (ORDER BY "o"."Seq") AS "Names" FROM "dbo"."tb_PP_Lotdetail" "o" GROUP BY "o"."lot_no"` |
| SQLite | 默认构建期否决：`Feature="字符串聚合排序"`，SQLite 3.39 基线不支持函数内 `ORDER BY`；打开 `AllowStringAggOrderByDowngrade = true` 后降级为 ``SELECT "o"."lot_no" AS "LotNo", GROUP_CONCAT("o"."Barcode", '|') AS "Names" FROM "dbo"."tb_PP_Lotdetail" AS "o" GROUP BY "o"."lot_no" ``（排序段整个丢弃） |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

条件聚合（`SumIf` / `CountIf`，五方言实测整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [lot_no] AS [LotNo], SUM(CASE WHEN [Barcode] = @p0 THEN [qty] END) AS [S], COUNT(CASE WHEN [Barcode] = @p1 THEN 1 END) AS [C] FROM [dbo].[tb_PP_Lotdetail] GROUP BY [lot_no]` |
| PostgreSQL | `SELECT "lot_no" AS "LotNo", SUM(CASE WHEN "Barcode" = @p0 THEN "qty" END) AS "S", COUNT(CASE WHEN "Barcode" = @p1 THEN 1 END) AS "C" FROM "dbo"."tb_PP_Lotdetail" GROUP BY "lot_no"` |
| MySQL | ``SELECT `lot_no` AS `LotNo`, SUM(CASE WHEN `Barcode` = @p0 THEN `qty` END) AS `S`, COUNT(CASE WHEN `Barcode` = @p1 THEN 1 END) AS `C` FROM `dbo`.`tb_PP_Lotdetail` GROUP BY `lot_no` `` |
| Oracle | `SELECT "lot_no" AS "LotNo", SUM(CASE WHEN "Barcode" = :p0 THEN "qty" END) AS "S", COUNT(CASE WHEN "Barcode" = :p1 THEN 1 END) AS "C" FROM "dbo"."tb_PP_Lotdetail" GROUP BY "lot_no"` |
| SQLite | `SELECT "lot_no" AS "LotNo", SUM(CASE WHEN "Barcode" = @p0 THEN "qty" END) AS "S", COUNT(CASE WHEN "Barcode" = @p1 THEN 1 END) AS "C" FROM "dbo"."tb_PP_Lotdetail" GROUP BY "lot_no"` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**差异点评**：五家都用 `CASE` 等价实现，**没有一家渲染出 `FILTER`**——整句证据见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.5。

`GROUPING SETS`（`Sql.GroupingSet`，SS / PG / OR 三方言实测整句；MY / LT 构建期否决，ROLLUP / CUBE 同属分组元素门禁）：

| 方言 | 实测结果 |
|---|---|
| SQL Server | `SELECT [t].[Id], [t].[lot_no] AS [LotNo], COUNT(*) AS [Cnt] FROM [dbo].[tiny] AS [t] GROUP BY GROUPING SETS (([t].[Id], [t].[lot_no]), ([t].[Id]), ())` |
| PostgreSQL | `SELECT "t"."Id", "t"."lot_no" AS "LotNo", COUNT(*) AS "Cnt" FROM "dbo"."tiny" AS "t" GROUP BY GROUPING SETS (("t"."Id", "t"."lot_no"), ("t"."Id"), ())` |
| MySQL | 构建期否决 `Feature="分组元素"`（MySQL 无 `GROUPING SETS`） |
| Oracle | `SELECT "t"."Id", "t"."lot_no" AS "LotNo", COUNT(*) AS "Cnt" FROM "dbo"."tiny" "t" GROUP BY GROUPING SETS (("t"."Id", "t"."lot_no"), ("t"."Id"), ())` |
| SQLite | 构建期否决 `Feature="分组元素"`（SQLite 无此语法） |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

## ④ 风险与构建期否决

- **静默错风险（设计取舍）**：SQLite 的 `group_concat` 要 3.44.0+ 才接受函数内 `ORDER BY`，本项目基线更低，因此带排序的 `StringAgg` 被构建期否决而不是渲染出一条目标库解析不了的 SQL；不要用「子查询先排序再聚合」绕过——SQLite 官方不保证顺序，那是假装等价。
- **静默错风险（设计取舍）**：条件聚合用 `CASE` 等价实现（`SUM(CASE WHEN …)` / `COUNT(CASE WHEN … THEN 1 END)`），**不用 `FILTER`**；证据库只断言片段与「不含 `FILTER`」，五方言整句见 ③（实测渲染，非 Golden）。
- **构建期否决**：`GROUPING SETS` / `ROLLUP` / `CUBE` —— SQLite 三种全否决、MySQL 仅部分 `ROLLUP` 否决；`GROUPING SETS` 的 MY / LT 实测报文为 `Feature="分组元素"`，SS / PG / OR 整句见 ③。`HAVING` 引用非分组列另有构建期守卫。
- **方言差异**：聚合函数名（`STRING_AGG` / `GROUP_CONCAT` / `LISTAGG`）、Oracle 的 `:` 参数前缀。
- **逃生舱**：确需 `FILTER` 或某种方言的分组元素时用 `Sql.Raw<T>()`，但要自己承担方言限制，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。

## ⑤ 验证与出处

- 分组聚合：`CrossDialect/14-GroupByRenderingTests.cs:33-62`；分组 + `Having` `:64-94`。
- `StringAgg` 无排序 `:77-101`（整句）；带排序四方言整句为**实测渲染**（非 Golden、未入测试基线），调用链取自 `CrossDialect/32-StringAggRenderingTests.cs:60-70,114-137`，LT 否决 `Feature="字符串聚合排序"` 与 `AllowStringAggOrderByDowngrade = true` 降级写法逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.4。
- 条件聚合：五方言整句为实测渲染，调用链取自 `CrossDialect/64-ConditionalAggregateTests.cs:51-86`，见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.5；`GROUPING SETS`（含 ROLLUP / CUBE 门禁）：三方言整句与 MY / LT 否决取自 `CrossDialect/69-GroupingElementTests.cs:130-171`，见 39 §2.6；数组形分组键一组完整 Golden：`CrossDialect/25-GroupBySlotRenderingTests.cs:43-65`。路径相对 `Sources/tests/`。
- 以上新增整句表**仅为实测渲染，非 Golden 断言、未入测试基线，未跨库实跑**；真库聚合语义另见 `RealDb.Tests/17-AggregateSubquery/01-BasicTests.cs`，本表 SQL 未取自其中。
