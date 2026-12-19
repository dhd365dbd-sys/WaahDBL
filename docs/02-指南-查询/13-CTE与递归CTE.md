# 13 CTE 与递归 CTE

> **一句话契约**：CTE 走「声明 → 装载 → 消费」三段式；递归边界用 `UNION` 时 SQL Server 与 Oracle 构建期抛 `Feature="CTE 递归边界算子"`（要求 `UNION ALL`）；`WithMaxRecursion` 仅 SQL Server 渲染 hint、MySQL 否决、其余无操作。

> 上一篇：[12 子查询与派生表](12-子查询与派生表.md)　｜　下一篇：[14 窗口函数](14-窗口函数.md)

## ① 一句话契约

CTE 是一个具名集合：`db.Ctes<T>(名)` 声明，`ctes["名"].Body = …` 装锚点、`ctes["名"].Union/UnionAll(…)` 装递归成员，`db.From<T>(ctes["名", "别名"])` 消费。递归成员必须自引用恰好一次，且边界算子受方言能力位约束。深度上限是方言事实，不是 ORM 能统一的东西。

## ② C# 例子

递归 CTE（边界用 `UNION`，PG / MySQL / SQLite 可渲染）：

```csharp
using WaahDBL;
using WaahDBL.Providers.PostgreSql;

using (var db = new WaahDBLContext(new WaahDBLOptions
{
    ConnectionString = "...",
    Dialect = new PostgreSqlDialect()
}))
{
    CteSet<CteTreeRow> ctes = db.Ctes<CteTreeRow>("tree");

    // 锚点
    ctes["tree"].Body = db.From<PpLotDetail>("m")
        .Select<PpLotDetail, CteTreeRow>(m => new CteTreeRow { Id = m.Id, LotNo = m.LotNo });

    // 递归成员：自引用恰好一次
    ctes["tree"].Union(db.From<PpLotDetail, CteTreeRow>(db["c"], ctes["tree", "t"])
        .InnerJoin<PpLotDetail, CteTreeRow>((c, t) => c.Id == t.Id)
        .Select<PpLotDetail, CteTreeRow, CteTreeRow>((c, t) => new CteTreeRow
        {
            Id = c.Id,
            LotNo = t.LotNo
        }));

    string sql = db.From<CteTreeRow>(ctes["tree", "x"]).ToRendered().Sql;
}
```

逃生舱式变体：把 `.Union(...)` 改成 `.UnionAll(...)` 可在 SS / OR 上通过边界守卫；`ctes["tree"].WithMaxRecursion(500)` 仅在 SQL Server 追加 hint。

## ③ 五方言 SQL 对照

递归边界用 `UNION`（**仅 PG / MY / LT 有整句 Golden；SS / OR 构建期否决**）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `构建期抛 NotSupportedException（Feature="CTE 递归边界算子"）`——SS 要求 `UNION ALL` |
| PostgreSQL | `WITH RECURSIVE "tree" AS (SELECT "m"."Id", "m"."lot_no" AS "LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "m" UNION SELECT "c"."Id", "t"."LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "c" INNER JOIN "tree" AS "t" ON "c"."Id" = "t"."Id") SELECT "x"."Id", "x"."LotNo" FROM "tree" AS "x"` |
| MySQL | ``WITH RECURSIVE `tree` AS (SELECT `m`.`Id`, `m`.`lot_no` AS `LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `m` UNION SELECT `c`.`Id`, `t`.`LotNo` FROM `dbo`.`tb_PP_Lotdetail` AS `c` INNER JOIN `tree` AS `t` ON `c`.`Id` = `t`.`Id`) SELECT `x`.`Id`, `x`.`LotNo` FROM `tree` AS `x` `` |
| Oracle | `构建期抛 NotSupportedException（Feature="CTE 递归边界算子"）`——OR 要求 `UNION ALL` |
| SQLite | `WITH RECURSIVE "tree" AS (SELECT "m"."Id", "m"."lot_no" AS "LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "m" UNION SELECT "c"."Id", "t"."LotNo" FROM "dbo"."tb_PP_Lotdetail" AS "c" INNER JOIN "tree" AS "t" ON "c"."Id" = "t"."Id") SELECT "x"."Id", "x"."LotNo" FROM "tree" AS "x"` |

其余断言（**前缀 / 包含断言，非整句 Golden**）：

| 方言 | `RECURSIVE` 关键字 | `WithMaxRecursion(500)` |
|---|---|---|
| SQL Server | `StartsWith("WITH [bom_tree]")` + 不含 `RECURSIVE` | `Assert.Contains("OPTION (MAXRECURSION 500)", sql)` 且位于结尾 |
| PostgreSQL | `StartsWith("WITH RECURSIVE")` | `DoesNotContain("OPTION", sql)` |
| MySQL | `StartsWith("WITH RECURSIVE")` | `构建期否决 Feature="CTE 递归深度上限"`，报文含 `cte_max_recursion_depth` / `SET SESSION` / `1000` |
| Oracle | `StartsWith("WITH \"bom_tree\"")` + 不含 `RECURSIVE` | `DoesNotContain("OPTION", sql)` |
| SQLite | ⚠ 无前缀断言 | `DoesNotContain("OPTION", sql)` |

**差异点评**：`WITH RECURSIVE` 前缀只有 PG / MY / LT 出现；SS / OR 写 `WITH [名]` / `WITH "名"`。改成 `UNION ALL` 时 SS / OR 可渲染，但证据库没有对应的整句 Golden，故本表不列。

## ④ 风险与构建期否决

- **静默错风险（设计取舍）**：递归边界用去重 `UNION` 时，SS / OR 要求 `UNION ALL`，否则 `Feature="CTE 递归边界算子"`。这不是保守限制——去重会改变递归树的展开语义；用 `UNION ALL` 前想清楚是否需要去重。
- **静默错风险（设计取舍）**：`WithMaxRecursion` 只有 SQL Server 真正渲染 hint，MySQL 构建期否决，PG / OR / LT 静默无操作。别把它当跨方言可用的深度上限。
- **方言差异（设计取舍）**：深度上限是方言事实——SQL Server 默认 100，`OPTION (MAXRECURSION n)` 可调；MySQL 默认 1000、只能通过会话变量 `cte_max_recursion_depth` 改、不能逐句写；PG / OR / LT 无此上限。这些数字是方言事实，不是 ORM 能力。
- **构建期否决**：多个递归成员 —— SS / MY / LT 合法，PG / OR 否决 `Feature="CTE 递归成员个数"`；列对齐 / 锚点 / 自引用次数（`R0` / `R1` / `R3`）另有守卫，证据库未给出对应 SQL。
- **逃生舱**：确需方言专属的递归语法时用 `Sql.Raw<T>()`，但会绕过形状守卫，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。

## ⑤ 验证与出处

- 递归边界 `UNION` 的 SS / OR 否决与 PG / MY / LT 整句：`CrossDialect/29-RecursiveCteShapeTests.cs:102-148`；多递归成员守卫同文件 `:295-351`。
- `RECURSIVE` 前缀与锚点/自引用守卫：`CrossDialect/10-CteRenderingTests.cs:188-262,236-250,316-373`。
- `WithMaxRecursion`：`CrossDialect/73-MaxRecursionRenderingTests.cs:118-127,251-283`（SS `Contains` hint、PG/OR/LT `DoesNotContain`、MY `Feature`）。路径相对 `Sources/tests/`。
- 以上表格**仅为渲染 / 守卫断言，未跨库实跑**；真库 CTE 语义另见 `RealDb.Tests/20-CteSelect/01-CteSelectTests.cs`，本表 SQL 未取自其中。
