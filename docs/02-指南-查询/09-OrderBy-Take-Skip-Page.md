# 09 OrderBy / Take / Skip / Page

> **一句话契约**：分页挂在投影链上，五家写法各异；`Page(1, n)` 退化为 take-only、没有 `OFFSET 0`；SQL Server 带 `Skip` 却缺 `ORDER BY` 时构建期抛 `Feature="分页"`。

> 上一篇：[08 Select 投影](08-Select投影.md)　｜　下一篇：[10 Distinct / Union / Intersect / Except](10-Distinct-Union-Intersect-Except.md)

## ① 一句话契约

`OrderBy` 决定顺序，`Take` / `Skip` / `Page(page, size)` 决定取哪一段。V46 起它们都在 `Select` 之后的投影链上。SQL Server 的 `OFFSET` 必须有 `ORDER BY`，所以这里有一道构建期门禁；其余四家不拦这一组合，但「不排序的分页」结果顺序无保证——这是需要自己规避的静默错。

## ② C# 例子

第 2 页、每页 10 条（五方言整句齐）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

string sql = db.From<TinyProbe>()
    .Select(x => x)
    .OrderBy<TinyProbe>(x => new object[] { x.Id })
    .Page(2, 10)
    .ToRendered().Sql;
```

第一页退化形态与原始 `Skip` / `Take`：

```csharp
// Page(1,10)：无 OFFSET 0
string first = db.From<TinyProbe>().Select(x => x)
    .OrderBy<TinyProbe>(x => new object[] { x.Id }).Page(1, 10)
    .ToRendered().Sql;

// SQL Server 上这句会构建期抛 Feature="分页"（缺 ORDER BY）
string bad = db.From<TinyProbe>().Select(x => x).Skip(10).Take(5).ToRendered().Sql;

// 只 Take 不带 ORDER BY 在 SQL Server 合法 → SELECT TOP (5) …
string ok = db.From<TinyProbe>().Select(x => x).Take(5).ToRendered().Sql;
```

## ③ 五方言 SQL 对照

`Page(2, 10)`：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id] OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10 OFFSET 10` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10 OFFSET 10 `` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10 OFFSET 10` |

`Page(1, 10)` ——退化成 take-only，**没有 `OFFSET 0`**：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT TOP (10) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] ORDER BY [Id]` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` ORDER BY `Id` LIMIT 10 `` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" FETCH FIRST 10 ROWS ONLY` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" ORDER BY "Id" LIMIT 10` |

**差异点评**：SQL Server 用 `OFFSET … FETCH NEXT …` / `TOP (n)`；PostgreSQL、MySQL、SQLite 用 `LIMIT … OFFSET …`；Oracle 用 `OFFSET … FETCH NEXT …` / `FETCH FIRST n ROWS ONLY`。

## ④ 风险与构建期否决

- **静默错风险（设计取舍）**：`Page(1, n)` 没有 `OFFSET 0`，SQL Server 走 `TOP (n)`、其余走 `LIMIT n`。不要靠「第一页也应该有 OFFSET 0」来做日志比对或缓存 key——第一页与第二页是两条不同的渲染分支。
- **静默错风险**：除 SQL Server 外的四家，`Skip + Take` 缺 `ORDER BY` 照常渲染，但结果顺序由库自定。分页要稳定，必须给 `ORDER BY` 一个唯一键。
- **构建期否决**：SQL Server `Skip(10).Take(5)` 无 `ORDER BY` → `NotSupportedException`，`Feature="分页"`，报文含 "ORDER BY"；SQL Server 只 `Take(5)` 无 `ORDER BY` 合法，渲染为 `SELECT TOP (5) [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny]`（不含 OFFSET）。
- **方言差异**：Oracle 的分页片段是 `FETCH FIRST n ROWS ONLY`，与 `OFFSET` 形态不能混用；`TOP (n)` 仅 SQL Server 有。
- **逃生舱**：确实要写库特有分页语法时用 `Sql.Raw<T>()`，但排序与参数化都得自己保证，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md)。

## ⑤ 验证与出处

- `Page(2,10)` 五方言逐字：`CrossDialect/26-PageRenderingTests.cs:59-78`；`Page(1,10)` 退化形态 `:80-102`。
- 守卫：SS `Skip+Take` 无 `ORDER BY` `:151-167`、SS 只 `Take` `:129-144`、其余四家 `:169-180`。路径相对 `Sources/tests/`。
- 以上**仅为渲染断言，未跨库实跑**；跨方言语义差异另见 [35 跨方言语义差异总表](../07-风险与边界/35-跨方言语义差异总表.md)。
