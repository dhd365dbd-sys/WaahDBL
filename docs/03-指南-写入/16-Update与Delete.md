# 16 Update 与 Delete

> **一句话契约**：`Update<T>()` / `Delete<T>()` 没有 `Where` 在构建期就被拦下（`Feature="UPDATE 无 Where"` / `"DELETE 无 Where"`），确需全表写用 `AllowAllRows()` 显式表态。

## ① 一句话契约

单表更新/删除必须带 `Where`；多表 DML 从 `From(...).Join(...)` 派生，方言形态分化明显：SQL Server / MySQL 保留 `JOIN`，PostgreSQL / SQLite 把连接条件平移进 `WHERE`，Oracle 与 SQLite 的多表 `DELETE` 直接构建期否决。

## ② C# 例子

单表 Update（带表位覆盖，取自 `36-TableOverrideRenderingTests.cs`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.Update<TinyProbe>(db.Table("tiny_202601"))
        .Set(x => x.LotNo, "L1")
        .Where(x => x.Id == 1)
        .ToRendered().Sql;
}
```

单表 Delete（按主键，TestDialect 整句来源 `BulkOperationTests.cs:269-282`）：

```csharp
string sql = db.Delete<TinyProbe>()
    .Where(x => x.Id == 1)
    .ToRendered().Sql;
```

多表 Update / Delete（从 `From` + `InnerJoin` 派生；取自 `07-MultiTableDmlRenderingTests.cs`）：

```csharp
string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
    .Update<DmlOrderProbe>()
    .AllowAllRows()
    .Set(o => o.Status, "Refunded")
    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
    .ToRendered().Sql;

string del = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
    .Delete<DmlOrderProbe>()
    .Where<DmlOrderProbe, DmlDetailProbe>((o, d) => d.Qty == 0)
    .ToRendered().Sql;
```

全表刷新的逃生口（明确声明意图，绕过无 `Where` 守卫）：

```csharp
db.Update<TinyProbe>().Set(x => x.LotNo, "x").AllowAllRows().Execute();
```

## ③ 五方言 SQL 对照

单表 Update，`db.Update<TinyProbe>(db.Table("tiny_202601")).Set(x=>x.LotNo,"L1").Where(x=>x.Id==1)`（五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `UPDATE [dbo].[tiny_202601] SET [lot_no] = @p0 WHERE [Id] = @p1` |
| PostgreSQL | `UPDATE "dbo"."tiny_202601" SET "lot_no" = @p0 WHERE "Id" = @p1` |
| MySQL | ``UPDATE `dbo`.`tiny_202601` SET `lot_no` = @p0 WHERE `Id` = @p1`` |
| Oracle | `UPDATE "dbo"."tiny_202601" SET "lot_no" = :p0 WHERE "Id" = :p1` |
| SQLite | `UPDATE "dbo"."tiny_202601" SET "lot_no" = @p0 WHERE "Id" = @p1` |

多表 Update（SS / PG / MY / LT 整句，Oracle 否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `UPDATE [o] SET [o].[status] = @p0 FROM [dbo].[t_order] AS [o] INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id] WHERE [d].[qty] = @p1` |
| PostgreSQL | `UPDATE "dbo"."t_order" AS "o" SET "status" = @p0 FROM "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p1 AND "o"."Id" = "d"."order_id"` |
| MySQL | ``UPDATE `dbo`.`t_order` AS `o` INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id` SET `o`.`status` = @p0 WHERE `d`.`qty` = @p1`` |
| Oracle | 构建期抛 `NotSupportedException`（`Feature="多表 UPDATE"`） |
| SQLite | `UPDATE "dbo"."t_order" AS "o" SET "status" = @p0 FROM "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p1 AND "o"."Id" = "d"."order_id"` |

多表 Delete（SS / PG / MY 整句，SQLite / Oracle 否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `DELETE [o] FROM [dbo].[t_order] AS [o] INNER JOIN [dbo].[t_detail] AS [d] ON [o].[Id] = [d].[order_id] WHERE [d].[qty] = @p0` |
| PostgreSQL | `DELETE FROM "dbo"."t_order" AS "o" USING "dbo"."t_detail" AS "d" WHERE "d"."qty" = @p0 AND "o"."Id" = "d"."order_id"` |
| MySQL | ``DELETE `o` FROM `dbo`.`t_order` AS `o` INNER JOIN `dbo`.`t_detail` AS `d` ON `o`.`Id` = `d`.`order_id` WHERE `d`.`qty` = @p0`` |
| Oracle | 构建期抛 `NotSupportedException`（`Feature="多表 DELETE"`） |
| SQLite | 构建期抛 `NotSupportedException`（`Feature="多表 DELETE"`） |

DELETE 按主键三行（调用链形态取自 `BulkOperationTests.cs:269-283`，换真实方言后实测）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `DELETE FROM [dbo].[tiny] WHERE [Id] IN (@p0, @p1, @p2)` |
| PostgreSQL | `DELETE FROM "dbo"."tiny" WHERE "Id" IN (@p0, @p1, @p2)` |
| MySQL | ``DELETE FROM `dbo`.`tiny` WHERE `Id` IN (@p0, @p1, @p2)`` |
| Oracle | `DELETE FROM "dbo"."tiny" WHERE "Id" IN (:p0, :p1, :p2)` |
| SQLite | `DELETE FROM "dbo"."tiny" WHERE "Id" IN (@p0, @p1, @p2)` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**差异点评**：单表形态五家骨架一致，只是引用符与 Oracle 的 `:pN`。多表形态分两派：SS / MySQL 保留 `JOIN` / `USING` 式连接结构，PG / SQLite 把 `ON o.Id = d.order_id` 平移成 `WHERE … AND o.Id = d.order_id`；Oracle 两家多表 DELETE 都被能力位否决。DELETE 按主键此前仅有 TestDialect 整句 `DELETE FROM "dbo"."t_order" WHERE "Id" IN (@p0, @p1, @p2)`，五方言整句已由实测渲染补全（见上表 ★）；五家骨架一致，仅引用符与 Oracle 的 `:pN` 不同。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：漏写 `Where` 的 `Update` / `Delete` 会改/删整张表，并返回一个看起来正常的“影响行数”。库在构建期拦下，`Feature="UPDATE 无 Where"` / `"DELETE 无 Where"`，**零 SQL 下发**（`Assert.Empty(connection.SqlLog)`）；报文同时含 "整张表" 与 "AllowAllRows"。不要用 `.Where(x => true)` 糊弄守卫——那是把全表写伪装成有条件的写，可读性反而更差；要全表写就显式 `AllowAllRows()`。
- **构建期否决**：多表 UPDATE 在 Oracle 否决（`Feature="多表 UPDATE"`）；多表 DELETE 在 Oracle 与 SQLite 否决（`Feature="多表 DELETE"`）。多表形态即便带 `Where`，无 `Where` 守卫同样生效。
- **方言差异**：PG / SQLite 的多表 DML 把连接条件写进 `WHERE`，语义上等价，但读 SQL 时别误以为少了 JOIN；Oracle 参数前缀 `:pN`。
- **逃生舱**：被否决的多表 DML，可拆成“先查主键 → 按主键单表写”，或用 `Sql.Raw<T>()` / `db.Ado` 裸 SQL；代价是失去能力位保护和参数化的自动接管，SQL 需自己按方言校对。

## ⑤ 验证与出处

- 整句 SQL：`WaahDBL.Dialect.Tests/CrossDialect/36-TableOverrideRenderingTests.cs:105-121`（单表 Update 五方言）、`07-MultiTableDmlRenderingTests.cs:37-42,86-90,134-139,182-186`（多表 Update）、`:60-64,108-112,157-161,190-260`（多表 Delete）。
- 守卫：`WaahDBL.Core.Tests/DmlRowScopeGuardTests.cs:37-172`（四个入口的无 `Where` 否决，零 SQL 下发）。DELETE 按主键：`WaahDBL.Core.Tests/BulkOperationTests.cs:269-282`（TestDialect 整句）；五方言整句为本次实测渲染，调用链形态取自同文件 `:269-283`，见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §1.3。
- 覆盖性质：以上均为**渲染 / 守卫断言，未跨库实跑**。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V56-Dml-Message-Precision-And-Delete-Coverage.md`、`MyOrm-V57-MultiTable-Dml-Dialect-Skeleton-Survey.md`、`V90-High-Frequency-and-Architecture-Audit.md`（无 `Where` 守卫）。

上一篇：[15 Insert](15-Insert.md) · 下一篇：[17 Upsert](17-Upsert.md)
