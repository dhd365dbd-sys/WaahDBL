# 10 Distinct / Union / Intersect / Except

> **一句话契约**：`Distinct` 与 `Union` / `UnionAll` / `Intersect` / `Except` 都作用于投影结果；Oracle 的差集关键字是 `MINUS`；列数/列义有构建期守卫。**证据库里没有一条整句 Golden，片段表只给关键字 / 结尾 / 守卫断言**；四算子串联已有五方言实测整句（见 ③ 末表，非 Golden）。

> 上一篇：[09 OrderBy / Take / Skip / Page](09-OrderBy-Take-Skip-Page.md)　｜　下一篇：[11 GroupBy / Having / 聚合](11-GroupBy-Having-聚合.md)

## ① 一句话契约

去重与集合运算让你把多条查询合成一条。四算子里只有差集有方言差异（Oracle 用 `MINUS`，其余用 `EXCEPT`）；`UNION` / `UNION ALL` / `INTERSECT` 五家同形。但证据库对本组**只给了片段断言**：关键字、compound 结尾的分页片段、守卫报文。因此片段表不提供整句 SQL，也不推断整句模板；四算子串联的实测整句见 ③ 末表。

## ② C# 例子

去重写在 `Select` 之后（SQL Server 词序为 `DISTINCT` 在 `TOP` 之前）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

string sql = db.From<TinyProbe>()
    .Select(x => x.LotNo)
    .Distinct()
    .Take(3)
    .ToRendered().Sql;   // SS: SELECT DISTINCT TOP (3) [lot_no] FROM [dbo].[tiny]
```

四算子串联（`ISetQuery` 的追加重载让三成员以上的左倾链可写）：

```csharp
var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
var c = db.From<TinyProbe>("c").Select(x => new { x.Id });
var d = db.From<TinyProbe>("d").Select(x => new { x.Id });
var e = db.From<TinyProbe>("e").Select(x => new { x.Id });

string sql = a.Union(b).UnionAll(c).Intersect(d).Except(e).ToRendered().Sql;
```

compound 结尾直接挂排序分页（不再外套 `SELECT * FROM (…) AS "sq"`）：

```csharp
string sql = a.Union(b).OrderBy(x => new object[] { x.Id }).Take(10).ToRendered().Sql;
```

## ③ 五方言 SQL 对照（前三张为片段断言，末表为实测整句）

**⚠ 本组的片段表没有一条整句 `Assert.Equal` Golden**：以下前三张表的每格都只是被断言存在的**片段**，不要拼成「整句五方言表」使用；末表的四算子串联是实测渲染整句（非 Golden）。

差集关键字（`left.Except(right).ToRendered().Sql` 只断言包含）：

| 方言 | 断言的片段（`Assert.Contains`） |
|---|---|
| SQL Server | `" EXCEPT "` |
| PostgreSQL | `" EXCEPT "` |
| MySQL | `" EXCEPT "` |
| Oracle | `" MINUS "` |
| SQLite | `" EXCEPT "` |

反向断言：Oracle 绝不出 `EXCEPT`，其余四家绝不出 `MINUS`。

`UNION` / `UNION ALL` / `INTERSECT`（五家同形，同样只断言包含）：

| 方言 | 断言的片段 |
|---|---|
| SQL Server | `" UNION "` / `" UNION ALL "` / `" INTERSECT "` |
| PostgreSQL | `" UNION "` / `" UNION ALL "` / `" INTERSECT "` |
| MySQL | `" UNION "` / `" UNION ALL "` / `" INTERSECT "` |
| Oracle | `" UNION "` / `" UNION ALL "` / `" INTERSECT "` |
| SQLite | `" UNION "` / `" UNION ALL "` / `" INTERSECT "` |

compound 结尾排序分页（`a.Union(b).OrderBy(...).Take(10)`，断言 `EndsWith`）：

| 方言 | 断言的结尾片段 |
|---|---|
| SQL Server | `" OFFSET 0 ROWS FETCH NEXT 10 ROWS ONLY"` |
| PostgreSQL | `" LIMIT 10"` |
| MySQL | `" LIMIT 10"` |
| Oracle | `" FETCH FIRST 10 ROWS ONLY"` |
| SQLite | `" LIMIT 10"` |

四算子串联（`Union → UnionAll → Intersect → Except`，五方言实测整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `(SELECT [a].[Id] FROM [dbo].[tiny] AS [a] UNION SELECT [b].[Id] FROM [dbo].[tiny] AS [b] UNION ALL SELECT [c].[Id] FROM [dbo].[tiny] AS [c]) INTERSECT SELECT [d].[Id] FROM [dbo].[tiny] AS [d] EXCEPT SELECT [e].[Id] FROM [dbo].[tiny] AS [e]` |
| PostgreSQL | `(SELECT "a"."Id" FROM "dbo"."tiny" AS "a" UNION SELECT "b"."Id" FROM "dbo"."tiny" AS "b" UNION ALL SELECT "c"."Id" FROM "dbo"."tiny" AS "c") INTERSECT SELECT "d"."Id" FROM "dbo"."tiny" AS "d" EXCEPT SELECT "e"."Id" FROM "dbo"."tiny" AS "e"` |
| MySQL | ``(SELECT `a`.`Id` FROM `dbo`.`tiny` AS `a` UNION SELECT `b`.`Id` FROM `dbo`.`tiny` AS `b` UNION ALL SELECT `c`.`Id` FROM `dbo`.`tiny` AS `c`) INTERSECT SELECT `d`.`Id` FROM `dbo`.`tiny` AS `d` EXCEPT SELECT `e`.`Id` FROM `dbo`.`tiny` AS `e` `` |
| Oracle | `((SELECT "a"."Id" FROM "dbo"."tiny" "a" UNION SELECT "b"."Id" FROM "dbo"."tiny" "b" UNION ALL SELECT "c"."Id" FROM "dbo"."tiny" "c") INTERSECT SELECT "d"."Id" FROM "dbo"."tiny" "d") MINUS SELECT "e"."Id" FROM "dbo"."tiny" "e"` |
| SQLite | `SELECT "a"."Id" FROM "dbo"."tiny" AS "a" UNION SELECT "b"."Id" FROM "dbo"."tiny" AS "b" UNION ALL SELECT "c"."Id" FROM "dbo"."tiny" AS "c" INTERSECT SELECT "d"."Id" FROM "dbo"."tiny" AS "d" EXCEPT SELECT "e"."Id" FROM "dbo"."tiny" AS "e"` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**实测可见的三处方言差异**：

1. Oracle 的差集关键字是 `MINUS`，不是 `EXCEPT`。
2. SS / PG / MY 给左倾链的前三项套括号；SQLite **完全不套括号**（左结合设计），右嵌套仍会被构建期否决 `Feature="集合运算括号"`。
3. Oracle 的别名不带 `AS`（`"dbo"."tiny" "a"`），其余四家带 `AS`。

**差异点评**：集合运算的差异集中在几处——差集关键字（Oracle `MINUS`）、compound 结尾分页形态、SQLite 的括号能力（串联整句的括号差异见上）。列数/列义一致由构建期守卫保证，不体现在 SQL 文本里。

## ④ 风险与构建期否决

- **静默错风险**：compound 成员自带 `ORDER BY` 却不带 `Take` 会被构建期否决（无分页时排序不穿透集合运算，静默接受等于骗人）；带 `Take` 的成员会被自动包成派生表，否则 `ORDER BY/LIMIT` 会作用于**整体**而不是该成员，行集悄悄变少。
- **静默错风险（设计取舍）**：`Distinct` 与 `OrderBy` 的链式顺序有守卫——某些顺序下排序列可能不在去重投影内，属于静默错结果，故在构建期拦。证据库未记录其 `Feature` 报文，以源码为准。
- **构建期否决**：两侧列数 / 列名 / 对应列类型不一致 → `Feature="集合运算列结构"`（报文含 "列数不一致" / "列名不一致" / "类型不一致"）；成员只带 `ORDER BY` → `Feature="集合运算成员排序"`；SQLite 需加括号的复合组合 → `Feature="集合运算括号"`。
- **方言差异**：Oracle 差集用 `MINUS`；compound 结尾分页各家不同（见上表）；SQLite 左倾链合法、右嵌套复合组合被否。
- **逃生舱**：手写 `UNION ALL` 裸 SQL 时，列结构守卫不再生效，列数与列义要自己对齐，见 [30 原生 SQL 与存储过程](../05-进阶/30-原生SQL与存储过程.md)。

## ⑤ 验证与出处

- 片段断言：`CrossDialect/16-SetOperationRenderingTests.cs:56-99`（差集关键字与反向断言）、`:104-122`（UNION/UNION ALL/INTERSECT）、`:133-158`（compound 结尾分页）、`:268,299`（SQLite 括号否决）。
- 串联与守卫：四算子串联五方言整句为**实测渲染**（非 Golden、未入测试基线），调用链取自 `CrossDialect/45-SetOperationAppendTests.cs:111-158`，逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.2；同文件 `:296-307`（成员排序 Feature）、`:417-472`（列结构三查）；列数/列义另见 `CrossDialect/47-SetOperationColumnGuardTests.cs` 与 `51-SetOperationParameterTests.cs`（均为 Feature/片段断言）。路径相对 `Sources/tests/`。
- 真库语义另见 `RealDb.Tests/01-Select/05-SetOperationTests.cs` 与 `RealDb.Tests/29-SetOperation/01-AppendTests.cs`，**本页 SQL 未取自其中**；片段表**仅为片段/守卫断言，串联整句为实测渲染（非 Golden），均未跨库实跑**。
- 设计取舍（V44 括号判据、V84 compound 自挂排序分页、V85 take-only 形态）见 [34 构建期否决清单](../07-风险与边界/34-构建期否决清单.md) 与 `MyOrmDocs/`。
