# 07 Where / WhereIf 与参数化

> **一句话契约**：`Where` 把 lambda 翻译成参数化谓词——字面值只进 `RenderedSql.Parameters`、不进 SQL 文本；`WhereIf(cond, ...)` 在 `cond=false` 时与不写逐字节相同；IN 列表三元素已有五方言实测整句（非 Golden），千级分块仍只有片段证据。

> 上一篇：[06 From / Join / 别名 / TableSlot](06-From-Join-别名-TableSlot.md)　｜　下一篇：[08 Select 投影](08-Select投影.md)

## ① 一句话契约

条件一律写成 lambda，渲染器把常量变成 `@p0` / `:p0` 参数（Oracle 用冒号），因此不要在 SQL 文本里搜字面值。`WhereIf` 是为动态条件准备的逃生口：条件不成立时它不挂谓词。IN 列表有分块行为（千级参数仍只有片段证据），三元素调用的五方言实测整句见 ③。

## ② C# 例子

参数化谓词（断言 `DoesNotContain("L001")`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var q = db.From<TinyProbe>().Where(x => x.LotNo == "L001");
string sql = q.ToRendered().Sql;                 // WHERE [lot_no] = @p0
var parameters = q.ToRendered().Parameters;      // "L001" 在这里
```

动态条件：`flag=false` 时与不写 `Where` 逐字节相同：

```csharp
string sql = db.From<TinyProbe>()
    .WhereIf(flag, x => x.LotNo == "L001")
    .ToRendered().Sql;
```

组合排序与 `Take`（展示各家的 `TOP` / `LIMIT` / `FETCH FIRST` 差异）：

```csharp
string sql = db.From<TinyProbe>()
    .Where(x => x.LotNo == "L001")
    .OrderBy(x => new object[] { x.Id })
    .Take(5)
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

`Where(x => x.LotNo == "L001")`（五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE [lot_no] = @p0` |
| PostgreSQL | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = @p0` |
| MySQL | ``SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE `lot_no` = @p0 `` |
| Oracle | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = :p0` |
| SQLite | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE "lot_no" = @p0` |

`WhereIf(false, ...)` ——与不写 `Where` 逐字节同：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] FROM [dbo].[tiny]` |
| PostgreSQL | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |
| MySQL | ``SELECT `Id`, `lot_no` FROM `dbo`.`tiny` `` |
| Oracle | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |
| SQLite | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |

`Where + 排序 + Take(5)`（五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE [lot_no] = @p0 ORDER BY [Id]` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = @p0 ORDER BY "Id" LIMIT 5` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE `lot_no` = @p0 ORDER BY `Id` LIMIT 5 `` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = :p0 ORDER BY "Id" FETCH FIRST 5 ROWS ONLY` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE "lot_no" = @p0 ORDER BY "Id" LIMIT 5` |

**IN 列表（`ids = {1,2,3}`，五方言实测整句）**：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no], [Barcode], [Seq], [qty], [created_at] FROM [dbo].[tb_PP_Lotdetail] WHERE [Seq] IN (@p0, @p1, @p2)` |
| PostgreSQL | `SELECT "Id", "lot_no", "Barcode", "Seq", "qty", "created_at" FROM "dbo"."tb_PP_Lotdetail" WHERE "Seq" IN (@p0, @p1, @p2)` |
| MySQL | ``SELECT `Id`, `lot_no`, `Barcode`, `Seq`, `qty`, `created_at` FROM `dbo`.`tb_PP_Lotdetail` WHERE `Seq` IN (@p0, @p1, @p2)`` |
| Oracle | `SELECT "Id", "lot_no", "Barcode", "Seq", "qty", "created_at" FROM "dbo"."tb_PP_Lotdetail" WHERE "Seq" IN (:p0, :p1, :p2)` |
| SQLite | `SELECT "Id", "lot_no", "Barcode", "Seq", "qty", "created_at" FROM "dbo"."tb_PP_Lotdetail" WHERE "Seq" IN (@p0, @p1, @p2)` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**差异点评**：参数前缀只有 Oracle 是 `:p0`，其余四家 `@p0`。千级参数的分块行为仍只有片段证据，不能据此推断分块后的整句模板。

## ④ 风险与构建期否决

- **静默错风险**：在 SQL 文本里搜 `"L001"` 搜不到就以为条件没生效。字面值在 `Parameters` 里——这是参数化的正确表现，不是 bug。
- **静默错风险**：`WhereIf` 的条件表达式有副作用或开销时，别指望它只在 `true` 时求值；把判断移到外面再传布尔值。
- **方言差异**：Oracle 占位符是 `:p0`。手写 `Sql.Raw<bool>("... @p0 ...")` 时 `@pN` 会被改成 `:pN`，两个命名空间并存，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。
- **构建期否决**：本章三组整句 SQL 无否决；IN 分块是渲染期行为，证据库未记录相关 `Feature`。
- **逃生舱**：`Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5")` 原样落地，库不解析——失去参数化与列引用检查，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。

## ⑤ 验证与出处

- 参数化：`SqlServer/SqlServerGoldenTests.cs:58`、`PostgreSql/PostgreSqlGoldenTests.cs:54`、`MySql/MySqlGoldenTests.cs:53`、`Oracle/OracleGoldenTests.cs:63`、`Sqlite/SqliteGeneratedGoldenTests.cs:58`。
- `WhereIf(false)`：`CrossDialect/26-PageRenderingTests.cs:106-116`、`Core.Tests/WhereIfPageTests.cs:60-66`；`Where+排序+Take`：`CrossDialect/02-CrossDialectGoldenTests.cs:63-80`。路径相对 `Sources/tests/`。
- IN 列表三元素整句为**实测渲染**（非 Golden、未入测试基线），调用链形态取自 `Sqlite/SqliteCoreGoldenTests.cs:79-93`，逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.1；千级分块仍仅片段：`CrossDialect/58-InChunkingTests.cs:121-123,185-186`（Oracle）。以上全部**仅为渲染断言，未跨库实跑**。
