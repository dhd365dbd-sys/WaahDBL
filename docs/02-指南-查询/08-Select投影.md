# 08 Select 投影

> **一句话契约**：`Select` 决定投影形状——整实体、匿名对象或部分列；V46 起 `Distinct` / `OrderBy` / 分页都挂在投影链上；别名省略规则五家渲染器恒开启，整句 Golden 覆盖「整实体投影」与「匿名部分投影 + 排序」两种形状。

> 上一篇：[07 Where / WhereIf 与参数化](07-Where-WhereIf-参数化.md)　｜　下一篇：[09 OrderBy / Take / Skip / Page](09-OrderBy-Take-Skip-Page.md)

## ① 一句话契约

投影链是查询的出口：`Select(x => x)` 出整实体，`Select(x => new { ... })` 出匿名形状，也可以只挑几列。同名属性省略 `AS`、改名属性保留 `AS` 的规则在渲染器里恒开启。想去重就在这条链上接着写 `Distinct()`——它不在 `From` 上。

## ② C# 例子

整实体投影（表位覆盖后按实体属性渲染）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

string sql = db.From<PpLotDetail>(db.Table("tiny_202601"))
    .Select(x => x)
    .ToRendered().Sql;
```

匿名投影与部分投影：

```csharp
string sql = db.From<TinyProbe>()
    .Select(x => new { x.Id, x.LotNo })
    .ToRendered().Sql;

string sql2 = db.From<PpLotDetail>("o")
    .Select(x => new { x.LotNo, Total = Sql.Sum(x.Qty) })
    .ToRendered().Sql;
```

去重（链在 `Select` 之后）：

```csharp
string sql = db.From<TinyProbe>()
    .Select(x => x.LotNo)
    .Distinct()
    .Take(3)
    .ToRendered().Sql;   // SS: SELECT DISTINCT TOP (3) [lot_no] FROM [dbo].[tiny]
```

> 多表整实体投影会带 `o_Id` 这类前缀，写法见 [12 子查询与派生表](12-子查询与派生表.md) 与 [06 From / Join / 别名 / TableSlot](06-From-Join-别名-TableSlot.md)。

## ③ 五方言 SQL 对照

整实体投影 `Select(x => x)`（五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny_202601]` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny_202601` `` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny_202601"` |

**差异点评**：`Id` 与属性同名，省略 `AS`；`lot_no` → `LotNo` 改名，保留 `AS`。这条规则五家一致。

匿名部分投影 + 排序，`db.From<TinyProbe>("t").Select(t => new { t.Id, t.LotNo }).OrderBy(r => new object[] { r.LotNo, r.Id.Desc() })`（五方言整句，逐字；带 `ORDER BY`，纯投影不带排序的整句仍只有 TestDialect）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [t].[Id], [t].[lot_no] AS [LotNo] FROM [dbo].[tiny] AS [t] ORDER BY [LotNo], [Id] DESC` |
| PostgreSQL | `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" AS "t" ORDER BY "LotNo" NULLS FIRST, "Id" DESC` |
| MySQL | ``SELECT `t`.`Id`, `t`.`lot_no` AS `LotNo` FROM `dbo`.`tiny` AS `t` ORDER BY `LotNo`, `Id` DESC`` |
| Oracle | `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" "t" ORDER BY "LotNo" NULLS FIRST, "Id" DESC` |
| SQLite | `SELECT "t"."Id", "t"."lot_no" AS "LotNo" FROM "dbo"."tiny" AS "t" ORDER BY "LotNo", "Id" DESC` |

**差异点评**：`t.Id` 同名省略 `AS`，`lot_no` → `LotNo` 改名保留 `AS`——与整实体投影同一条规则。PostgreSQL / Oracle 的 `ORDER BY "LotNo" NULLS FIRST` 是默认 NULL 排序差异（这两家把 NULL 当最大值），SS / MY / LT 无此后缀。此处 `ORDER BY` 引用的是**结果列别名**（不带表限定），五家都允许。

其余投影形状（纯部分投影如 `new { x.LotNo, Total = Sql.Sum(x.Qty) }`、别名改写 `new { Name = x.LotNo }`）**只有 TestDialect 单方言整句，无五方言 Golden**：`SELECT "lot_no" FROM "dbo"."t_order"` / `SELECT "Id", "lot_no" AS "Name", "qty" AS "Qty" FROM "dbo"."t_order"` / `SELECT "Id", "status" AS "Status" FROM "dbo"."t_order"`；整实体多表形如 `SELECT "o"."Id" AS "o_Id", ... FROM "dbo"."t_whole_order" AS "o" INNER JOIN "dbo"."t_whole_cust" AS "c" ON "o"."cust_id" = "c"."Id"`。这些**不是**五方言对照表，不可据此推断别家输出。

## ④ 风险与构建期否决

- **静默错风险**：把「同名省略 AS」当成某家方言特性。它是渲染器统一规则，与方言无关；整句证据缺的是跨库断言，不是渲染行为差异——有疑问就用 `ToRendered()` 自查。
- **静默错风险**：在 `From` 上找 `Distinct()` / `OrderBy()`。V46 起这些结果集级操作已移到投影链，别按旧 API 记忆写。
- **构建期否决**：本章整句 SQL 无否决；`Distinct` 与 `OrderBy` 的链式顺序在集合运算场景另有守卫，见 [10 集合运算](10-Distinct-Union-Intersect-Except.md)。
- **方言差异**：`Distinct` + `Take` 的词序在 SQL Server 是 `SELECT DISTINCT TOP (3)`（写反成 `TOP (3) DISTINCT` 是语法错），其他方言走后缀 `LIMIT`。
- **逃生舱**：`Sql.Raw<T>()` 可投影原样表达式，但别名省略与列引用检查不再生效，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。

## ⑤ 验证与出处

- 整实体投影：`CrossDialect/36-TableOverrideRenderingTests.cs:66-79`（五方言整句）。
- 匿名部分投影 + 排序：`CrossDialect/24-OrderByArrayRenderingTests.cs:129-149`（`投影后排序_引用结果列别名_五方言对照`，五方言整句）。
- 其余投影形状 / 别名省略：`Core.Tests/CoreQueryRenderingTests.cs:28-63`、`Core.Tests/ColumnAliasOmitTests.cs:33-72`、`Core.Tests/WholeEntityProjectionTests.cs:100-128`（**仅 TestDialect 断言，无五方言整句**）。
- `Distinct().Take(3)` 的 SQL Server 词序：`SqlServer/SqlServerGoldenTests.cs:141`（仅 SS 单方言整句，未列入上表）。路径相对 `Sources/tests/`。
- 以上**仅为渲染断言，未跨库实跑**；真库投影语义另见 `RealDb.Tests/01-Select/01-ProjectionTests.cs`，本表 SQL 未取自其中。
