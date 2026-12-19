# 24 CASE / Cast / Sql.Raw

> **一句话契约**：`Sql.Case` / `Sql.CaseWhen` 的条件表达式五库同构；`Sql.Func.Cast().As<T>()` 的类型名按方言映射；`Sql.Raw<T>()` 把片段**原样落地、不解析**——`@pN` 与 `@name` 是两个命名空间；Oracle 的空串即 NULL，空串写在值位构建期否决。

## ① 一句话契约

前两者是“受控翻译”：条件结构一致、类型名各家不同。`Sql.Raw<T>()` 是逃生舱而非翻译器——它不解析你写的片段，也不替你校验跨方言语义，所以 `@p0`（自动生成参数）和 `@name`（`Sql.Param` 命名参数）必须分清。

## ② C# 例子

CASE 简单式与搜索式（取自 `27-CaseDualFormRenderingTests.cs`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.From<PpLotDetail>("p")
        .Select(x => new
        {
            Level = Sql.Case(x.LotNo).When("OK", 3).When("NG", 2).Else(1).End()
        })
        .ToRendered().Sql;

    string searched = db.From<PpLotDetail>("p")
        .Select(x => new
        {
            Level = Sql.CaseWhen(x.Seq > 10, 1).Else(2).End()
        })
        .ToRendered().Sql;
}
```

Cast（`04-FunctionGapTests.cs`）：

```csharp
string sql = db.From<EqualityProbe>()
    .Where(x => Sql.Func.Cast(x.Amt).As<int>() > 5)
    .ToRendered().Sql;   // SS: CAST([amt] AS INT) / PG: CAST("amt" AS INTEGER)
```

Sql.Raw 谓词位与带参版（`31-P82RawFragmentTests.cs`）：

```csharp
string sql = db.From<TinyProbe>()
    .Where(x => Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5"))
    .ToRendered().Sql;

string withParam = db.From<TinyProbe>()
    .Where(x => x.Id > 1 && Sql.Raw<bool>("dbo.Fn_Score(lot_no) > @n", Sql.Param("n", 5m)))
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

CASE 简单式（五方言整句，`Sql.Case(x.LotNo).When(...).When(...).Else(1).End()`）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT CASE [p].[lot_no] WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS [Level] FROM [dbo].[tb_PP_Lotdetail] AS [p]` |
| PostgreSQL | `SELECT CASE "p"."lot_no" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" AS "p"` |
| MySQL | ``SELECT CASE `p`.`lot_no` WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS `Level` FROM `dbo`.`tb_PP_Lotdetail` AS `p` `` |
| Oracle | `SELECT CASE "p"."lot_no" WHEN :p0 THEN :p1 WHEN :p2 THEN :p3 ELSE :p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" "p"` |
| SQLite | `SELECT CASE "p"."lot_no" WHEN @p0 THEN @p1 WHEN @p2 THEN @p3 ELSE @p4 END AS "Level" FROM "dbo"."tb_PP_Lotdetail" AS "p"` |

CASE `THEN` 位标量子查询（分页模板，五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT CASE WHEN [p].[Seq] > @p0 THEN (SELECT TOP (1) [inner].[qty] FROM [dbo].[tb_PP_Lotdetail] AS [inner] WHERE [inner].[Seq] > @p1 ORDER BY [inner].[Seq] DESC) ELSE @p2 END AS [LatestQty] FROM [dbo].[tb_PP_Lotdetail] AS [p]` |
| PostgreSQL | `SELECT CASE WHEN "p"."Seq" > @p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" AS "inner" WHERE "inner"."Seq" > @p1 ORDER BY "inner"."Seq" DESC LIMIT 1) ELSE @p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" AS "p"` |
| MySQL | ``SELECT CASE WHEN `p`.`Seq` > @p0 THEN (SELECT `inner`.`qty` FROM `dbo`.`tb_PP_Lotdetail` AS `inner` WHERE `inner`.`Seq` > @p1 ORDER BY `inner`.`Seq` DESC LIMIT 1) ELSE @p2 END AS `LatestQty` FROM `dbo`.`tb_PP_Lotdetail` AS `p` `` |
| Oracle | `SELECT CASE WHEN "p"."Seq" > :p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" "inner" WHERE "inner"."Seq" > :p1 ORDER BY "inner"."Seq" DESC FETCH FIRST 1 ROWS ONLY) ELSE :p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" "p"` |
| SQLite | `SELECT CASE WHEN "p"."Seq" > @p0 THEN (SELECT "inner"."qty" FROM "dbo"."tb_PP_Lotdetail" AS "inner" WHERE "inner"."Seq" > @p1 ORDER BY "inner"."Seq" DESC LIMIT 1) ELSE @p2 END AS "LatestQty" FROM "dbo"."tb_PP_Lotdetail" AS "p"` |

`Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5")` 谓词位（原样落地，五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (dbo.Fn_Score(lot_no) > 5)` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE (dbo.Fn_Score(lot_no) > 5)`` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |

`DEFAULT VALUES` / `SET DEFAULT` 三种形态（五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[t_order] DEFAULT VALUES`；`UPDATE … SET <col> = DEFAULT WHERE …` |
| PostgreSQL | `INSERT INTO "dbo"."t_order" DEFAULT VALUES`；`UPDATE … SET <col> = DEFAULT WHERE …` |
| MySQL | ``INSERT INTO `dbo`.`t_order` () VALUES ()``；`UPDATE … SET <col> = DEFAULT WHERE …` |
| Oracle | `INSERT INTO "dbo"."t_order" ("Id", "status") VALUES (DEFAULT, DEFAULT)`；`UPDATE … SET <col> = DEFAULT WHERE …` |
| SQLite | `INSERT INTO "dbo"."t_order" DEFAULT VALUES`；UPDATE 的 `SET DEFAULT` 构建期否决（`Feature="SET DEFAULT"`） |

**差异点评**：CASE 简单式五库同构，只有引用符与 Oracle 的 `:pN`；`THEN` 位子查询的分页后缀各家不同（SS `TOP (1)` / PG·MY·LT `LIMIT 1` / OR `FETCH FIRST 1 ROWS ONLY`）。`Sql.Raw` 片段在五家**逐字节相同**——它不解析、不改写。`DEFAULT VALUES` 上 MySQL 走空列清单、Oracle 逐列给 `DEFAULT`。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：`Sql.Raw<T>()` **原样落地不解析**，库不替你做方言校对。带参版有**两个命名空间**：`@pN` 是框架自动生成的参数，`@name` 是 `Sql.Param("name", value)` 的命名参数——混用会生成你意想不到的参数集合。`Sql.Raw` 内部**不能嵌** `Sql.Func.*` / `Sql.Case` / `Sql.CaseWhen`（`31` 号注释 P82），写了就不受库的翻译保护。
- **静默错风险**：Oracle 的空串即 NULL。空串写在投影常量 / `COALESCE` / `Length` / `CASE` / 闭包变量 / `ValuesRaw` 等位，Oracle 一律**构建期否决**（报文含 "空字符串" / "NULL"），因为写了也不会是你想要的结果；其余四家只断言参数化值，证据库 ⚠ **无渲染 SQL 文本断言**（`62-EmptyStringValueTests.cs:51-217`）。
- **构建期否决**：简单式与搜索式 CASE **混用**被否决（`27` 号 :203-228）；SQLite 的 `SET DEFAULT` 否决 `Feature="SET DEFAULT"`；`Sql.Raw` 内部嵌受控表达式按 P82 规则被拒。
- **方言差异**：Cast 的类型名按方言映射——SS `CAST([amt] AS INT)` / PG `CAST("amt" AS INTEGER)` / MY ``CAST(`amt` AS SIGNED)`` / OR `CAST("amt" AS NUMBER(10))` / LT `CAST("amt" AS INTEGER)`（`04-FunctionGapTests.cs:167-207`），别把 C# 类型名当成 SQL 类型名。
- **逃生舱**：`Sql.Raw<T>()` 本身就是逃生舱；代价是跨方言假设全部由你负责。真正要可移植，就把逻辑拆回 `Sql.Case` / `Sql.Func.*` 组合（它们可任意组合，见 P82 注释）。

## ⑤ 验证与出处

- CASE：`WaahDBL.Dialect.Tests/CrossDialect/27-CaseDualFormRenderingTests.cs:41-68`（简单式）、`:71-98`（搜索式）、`:106-141`（`THEN` 位子查询）、`:203-228`（混用否决）。
- Raw：`WaahDBL.Dialect.Tests/CrossDialect/31-P82RawFragmentTests.cs:80-122`（谓词位整句，带参版 `@n` → OR `:n`、`@p0` → OR `:p0`）。
- DEFAULT：`WaahDBL.Dialect.Tests/CrossDialect/44-DefaultValueTests.cs:56-94,142-160`（`DEFAULT VALUES` / `SET DEFAULT` 五方言）。Cast：`04-FunctionGapTests.cs:167-207`。空串：`62-EmptyStringValueTests.cs:51-217`（片段 / 报文，⚠ 无渲染 SQL）。
- 覆盖性质：以上均为**渲染 / 片段 / 守卫断言，未跨库实跑**。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V39-Case-Dual-Form-And-Func-Like.md`、`V30-Cast-Target-Type-Matrix.md`、`V68-Sql-Beautify-Controls.md`；P82（`Sql.Raw<T>` 单泛型入口）见 `31` 号注释。

上一篇：[23 行内极值](23-行内极值.md) · 下一篇：[25 值转换器](25-值转换器.md)
