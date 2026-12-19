# 06 From / Join / 别名 / TableSlot

> **一句话契约**：`From<T...>(slot, alias)` 把模型类型绑到表位与别名，后续 `Join` / `Where` / `Select` 都按别名引用；`db.Table(name, alias)` 可在同一模型上覆盖物理表名，MySQL 的 `FULL JOIN` 构建期否决。

> 上一篇：[05 Context 生命周期与配置](05-Context生命周期与配置.md)　｜　下一篇：[07 Where / WhereIf 与参数化](07-Where-WhereIf-参数化.md)

## ① 一句话契约

表位（TableSlot）是「哪张物理表 + 哪个别名」的组合。别名一旦声明，链上后续都用它；泛型参数顺序可与 `From` 不同，绑定按参数位置对应的别名走。`db.Table(...)` 让你用同一个模型类型指向不同的物理表（分表场景）。`FullJoin` 在 MySQL 被能力位拦在构建期。

## ② C# 例子

表位覆盖 + INNER JOIN + 匿名投影（两条不同物理表，同一模型）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

string sql = db
    .From<TinyProbe, TinyProbe>(
        db.Table("tiny_202601", "o"),
        db.Table("tiny_202602", "i"))
    .InnerJoin<TinyProbe, TinyProbe>((o, i) => o.Id == i.Id)
    .Select((o, i) => new { o.Id, o.LotNo, RightId = i.Id, RightLotNo = i.LotNo })
    .ToRendered().Sql;
```

RIGHT JOIN 与别名（同一写法换 `RightJoin`）：

```csharp
string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
    .RightJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
    .Select((o, d) => new { o.Id, d.Qty })
    .ToRendered().Sql;
```

FULL JOIN：SS / PG / OR / LT 同形 `FULL JOIN`；MySQL 调用 `.FullJoin<...>(...)` 即在构建期抛 `Feature="JOIN"`。整句见 ③，派生表的挂载写法见 [12 子查询与派生表](12-子查询与派生表.md)。

## ③ 五方言 SQL 对照

`INNER JOIN`（表位覆盖 + 别名 + 匿名投影，五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[Id], [o].[lot_no] AS [LotNo], [i].[Id] AS [RightId], [i].[lot_no] AS [RightLotNo] FROM [dbo].[tiny_202601] AS [o] INNER JOIN [dbo].[tiny_202602] AS [i] ON [o].[Id] = [i].[Id]` |
| PostgreSQL | `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" AS "o" INNER JOIN "dbo"."tiny_202602" AS "i" ON "o"."Id" = "i"."Id"` |
| MySQL | ``SELECT `o`.`Id`, `o`.`lot_no` AS `LotNo`, `i`.`Id` AS `RightId`, `i`.`lot_no` AS `RightLotNo` FROM `dbo`.`tiny_202601` AS `o` INNER JOIN `dbo`.`tiny_202602` AS `i` ON `o`.`Id` = `i`.`Id` `` |
| Oracle | `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" "o" INNER JOIN "dbo"."tiny_202602" "i" ON "o"."Id" = "i"."Id"` |
| SQLite | `SELECT "o"."Id", "o"."lot_no" AS "LotNo", "i"."Id" AS "RightId", "i"."lot_no" AS "RightLotNo" FROM "dbo"."tiny_202601" AS "o" INNER JOIN "dbo"."tiny_202602" AS "i" ON "o"."Id" = "i"."Id"` |

`RIGHT JOIN`（五方言整句齐）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o] RIGHT JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]` |
| PostgreSQL | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" RIGHT JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"` |
| MySQL | ``SELECT `o`.`Id`, `d`.`qty` AS `Qty` FROM `dbo`.`t_order` AS `o` RIGHT JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id` `` |
| Oracle | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" "o" RIGHT JOIN "dbo"."t_detail" "d" ON "o"."Id" = "d"."order_id"` |
| SQLite | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" RIGHT JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"` |

`FULL JOIN`（SS / PG / OR / LT 四方言实测整句，MY 构建期否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [o].[Id], [d].[qty] AS [Qty] FROM [dbo].[t_order] AS [o] FULL JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id]` |
| PostgreSQL | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" FULL JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"` |
| MySQL | 构建期否决：`Feature="JOIN"`，`SupportsFullJoin=false`，不出 SQL；出路是改写为 `LEFT JOIN ∪ RIGHT JOIN`（自动改写拿不到主键，不做） |
| Oracle | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" "o" FULL JOIN "dbo"."t_detail" "d" ON "o"."Id" = "d"."order_id"` |
| SQLite | `SELECT "o"."Id", "d"."qty" AS "Qty" FROM "dbo"."t_order" AS "o" FULL JOIN "dbo"."t_detail" AS "d" ON "o"."Id" = "d"."order_id"`（3.39 基线放行） |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**差异点评**：`TableSlot` 改变的是 `FROM` 里的物理表名，投影与 `ON` 仍用别名；Oracle 的别名位置依旧无 `AS`。`LEFT JOIN` 派生表见 [12 子查询与派生表](12-子查询与派生表.md)。

## ④ 风险与构建期否决

- **静默错风险**：`From` 声明了两个表位却只给一个别名，或 `Join` 的 lambda 参数与表位顺序对不上——引用会落到别的表上。多表查询一律在所有 lambda 里显式写别名，并用 `ToRendered()` 核对 `FROM` / `ON`。
- **构建期否决**：MySQL `FULL JOIN` → `Feature="JOIN"`（`SupportsFullJoin=false`）；改法是拆成 `LEFT JOIN` + `UNION` + `RIGHT JOIN`（见 [10 集合运算](10-Distinct-Union-Intersect-Except.md)），或走裸 SQL。
- **方言差异**：Oracle 别名无 `AS`（写 `AS` 即 ORA-00933）；SQLite 从 3.39 才支持 RIGHT/FULL JOIN，能力位按方言固定，别按本地引擎版本推断。
- **逃生舱**：`db.Table("schema", "name")` 覆盖表名之外，还可 `Sql.Raw<T>()` 写谓词；但别名解析与列引用不再被检查，代价自己承担。

## ⑤ 验证与出处

- INNER JOIN 五方言整句：`CrossDialect/36-TableOverrideRenderingTests.cs:85-101`。
- RIGHT JOIN 整句 `:47-72`、否决 `:168-204`：`CrossDialect/17-JoinRenderingTests.cs`。LEFT JOIN 派生表见 `CrossDialect/09-SubQueryRenderingTests.cs:68-91`。路径相对 `Sources/tests/`。
- FULL JOIN 四方言整句与 MY 否决为**实测渲染**（非 Golden、未入测试基线），调用链取自 `CrossDialect/17-JoinRenderingTests.cs:101-125`，逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.9。
- 以上表格**仅为渲染断言，未跨库实跑**；能力位与守卫见 [34 构建期否决清单](../07-风险与边界/34-构建期否决清单.md)。
