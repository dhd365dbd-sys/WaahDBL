# 19 Output 与 Returning

> **一句话契约**：`.Output<T>(...)` 让 DML 回读结果集；SQL Server 的 `OUTPUT` 子句写在 `VALUES` / `WHERE` **之前**，PostgreSQL / SQLite 的 `RETURNING` 写在**句末**，MySQL / Oracle 构建期否决（`Feature="OUTPUT"`）。

## ① 一句话契约

同一条 `.Output(...)` 链落到不同方言，子句位置截然不同——这是渲染层处理的，不是你手写字符串。要核对位置，用 `ToRendered().Sql` 亲眼确认。

## ② C# 例子

Insert 回读单列（取自 `OutputTests.cs:18-34`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.InsertInto<OrderProbe>()
        .Columns(o => new { o.LotNo, o.Qty, o.Status })
        .Values(new OrderProbe { LotNo = "L001", Qty = 100m, Status = "Pending" })
        .Output<int>(x => x.Id)
        .ToRendered().Sql;
}
```

Update 回读新旧对照（双参 lambda，新值 `n` / 旧值 `o`）：

```csharp
string sql = db.Update<OrderProbe>()
    .Set(o => o.Status, "Paid")
    .Where(o => o.Id == 1)
    .Output<OrderStatusSnapshot>((n, o) => new OrderStatusSnapshot
    {
        New = n.Status,
        Old = o.Status,
    })
    .ToRendered().Sql;
```

Delete 回读整行（`deleted` 伪表）：

```csharp
string sql = db.Delete<OrderProbe>()
    .Where(o => o.Status == "Cancelled")
    .Output<OrderProbe>(x => x)
    .ToRendered().Sql;
```

匿名投影（别名取匿名类型属性名，列位置取列名）：

```csharp
string sql = db.InsertInto<OrderProbe>()
    .Columns(o => new { o.Qty })
    .Values(new OrderProbe { Qty = 1m })
    .Output<object>(i => new { i.LotNo, i.Qty })
    .ToRendered().Sql;
```

流式回读（`.Stream()` 延迟枚举，与 `ToList()` 形状一致，五引擎真库测过）：

```csharp
using System.Linq;

List<int> ids = db.InsertInto<Scratch>()
    .Columns(x => new { x.Name, x.Qty })
    .Values(new Scratch { Name = "out-stream", Qty = 2.5m })
    .Output(x => x.Id)
    .Stream()          // 延迟执行：连接/读器生命周期绑在枚举器上
    .ToList();         // 强制走完枚举
```

## ③ 五方言 SQL 对照

`05-OutputRenderingTests.cs` 此前只断言关键字先后位置（SS / PG / LT 仅有片段 / 位置断言，MY / OR 构建期否决），整句现由实测渲染补全：SQL Server 的 `OUTPUT` 紧跟目标/赋值段、在 `VALUES` / `WHERE` **之前**；PG / SQLite 的 `RETURNING` 在整句**最后**。

**Insert + Output**：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tiny] ([lot_no]) OUTPUT inserted.[Id] VALUES (@p0)` |
| PostgreSQL | `INSERT INTO "dbo"."tiny" ("lot_no") VALUES (@p0) RETURNING "Id"` |
| MySQL | 构建期否决：`Feature="OUTPUT"`，MySQL 不支持 DML 返回结果集 |
| Oracle | 构建期否决：`Feature="OUTPUT"`，Oracle 的 `RETURNING INTO` 只进 PL/SQL 变量，不是结果集 |
| SQLite | `INSERT INTO "dbo"."tiny" ("lot_no") VALUES (@p0) RETURNING "Id"` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**Update + Output**：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `UPDATE [dbo].[tiny] SET [lot_no] = @p0 OUTPUT inserted.[Id] WHERE [Id] = @p1` |
| PostgreSQL | `UPDATE "dbo"."tiny" SET "lot_no" = @p0 WHERE "Id" = @p1 RETURNING "Id"` |
| MySQL / Oracle | 构建期否决 `Feature="OUTPUT"`（同上） |
| SQLite | `UPDATE "dbo"."tiny" SET "lot_no" = @p0 WHERE "Id" = @p1 RETURNING "Id"` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**Delete + Output**：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `DELETE FROM [dbo].[tiny] OUTPUT deleted.[Id] WHERE [Id] = @p0` |
| PostgreSQL | `DELETE FROM "dbo"."tiny" WHERE "Id" = @p0 RETURNING "Id"` |
| MySQL / Oracle | 构建期否决 `Feature="OUTPUT"`（同上） |
| SQLite | `DELETE FROM "dbo"."tiny" WHERE "Id" = @p0 RETURNING "Id"` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

注意区分**两个不同入口**：上面表格的 `.Values(...)` 链只有片段；而 `.DefaultValues().Output(o => new { o.Id })` 在 SS / PG / SQLite 三家有**真方言整句**（方言经 `ByName` 取得，非 TestDialect）：

| 方言 | `ToRendered().Sql`（`DefaultValues() + Output`，整句） |
|---|---|
| SQL Server | `INSERT INTO [dbo].[t_order] OUTPUT inserted.[Id] AS [Id] DEFAULT VALUES`（`OUTPUT` 在 `DEFAULT VALUES` **之前**） |
| PostgreSQL | `INSERT INTO "dbo"."t_order" DEFAULT VALUES RETURNING "Id" AS "Id"`（`RETURNING` 在**之后**） |
| SQLite | `INSERT INTO "dbo"."t_order" DEFAULT VALUES RETURNING "Id" AS "Id"` |
| MySQL | 构建期抛 `NotSupportedException`（`Feature="OUTPUT"`） |
| Oracle | 构建期抛 `NotSupportedException`（`Feature="OUTPUT"`） |

TestDialect 的三条**整句** Golden（`Core.Tests/OutputTests.cs`，仅证明渲染骨架，不代表真实方言）：

| 语句 | `ToRendered().Sql` |
|---|---|
| Insert | `INSERT INTO "dbo"."t_order" ("lot_no", "qty", "status") OUTPUT inserted.Id VALUES (@p0, @p1, @p2)` |
| Update | `UPDATE "dbo"."t_order" SET "status" = @p0 OUTPUT inserted.status AS New, deleted.status AS Old WHERE "Id" = @p1` |
| Delete | `DELETE FROM "dbo"."t_order" OUTPUT deleted.Id WHERE "status" = @p0` |

**差异点评**：SQL Server 用 `inserted.*` / `deleted.*` 伪表，子句紧贴 `INSERT` / `UPDATE` / `DELETE` 之后（真方言整句里 `OUTPUT` 甚至在 `DEFAULT VALUES` 之前）；PG / SQLite 的 `RETURNING` 列直接写在句末，没有伪表前缀。TestDialect 的三条整句只能拿来理解骨架与别名规则（如匿名投影 `i.LotNo` → `inserted.lot_no AS LotNo`），不要当成某方言的可执行 SQL；要看真方言，用上面 `DefaultValues()` 那张表。

### 回读的执行方式：`ToList()` vs `Stream()`

这是**执行方式**差异，不改变上面的 SQL 对照。`.Output(...)` 的结果有两种出口，二者产出的 SQL 相同、行为不同：

| 出口 | 行为 | 适用 |
|---|---|---|
| `.ToList()` | 立即执行、一次性物化、读完即关读器 | 默认选择；有测试、最简单 |
| `.Stream()` | 返回 `yield` 迭代器，延迟执行；连接/读器生命周期绑在**枚举器**上 | 结果集大、要边读边处理时；五引擎真库测过（形状与 `ToList` 一致 + 提前 `break` 不留悬空读器） |

`.Stream()` 的 `OUTPUT/RETURNING` SQL 与 `.ToList()` 同一条链生成，没有独立的整句 Golden；新增的是**真库行为验证**（见 ⑤）。注意 `.StreamAsync()` 目前没有走 OUTPUT 链的用例（见 [38 测试覆盖边界](../07-风险与边界/38-测试覆盖边界与未测功能.md) ②）。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：`Output<object>(i => new { i.LotNo, i.Qty })` 的**别名取匿名类型的属性名**（`LotNo`），**列位置取数据库列名**（`lot_no`）。属性名与列名故意写错，渲染出来仍是合法 SQL，但回读对象字段对不上真实列——证据库专门有 `Insert_Output匿名类型_属性名与列名不同` 用例钉住这一点，写投影时要逐个核对。
- **静默错风险（Stream）**：`.Stream()` 是延迟迭代器，底层读器绑在枚举器上。提前 `break` 或枚举完不 `Dispose`，可能留下没关的读器——下一次在同一连接发查询会报「已有打开的 DataReader」。用 `foreach`（编译后自动 `Dispose`）或包一层 `using`，别把枚举器丢半路。真库用例专门测了「break 后同连接再查一条」不遗留读器。
- **构建期否决**：MySQL / Oracle 的 `.Output(...)` 直接否决，`Feature="OUTPUT"`（证据库 `:61-335` 的位置断言只覆盖 SS / PG / LT）。要跨库回读，别指望 `.Output(...)` 在五家都能跑。
- **方言差异**：子句位置（SS 在前、PG / LT 在末）是最直观的差异；Oracle 的 `RETURNING` 语义在 MERGE / Upsert 侧另有否决——旧值投影在 MySQL / Oracle 否决，PG / SQLite 也否决（详见 [17 Upsert](17-Upsert.md) 的 `OnlyUpdateWhenChanged` 段）。
- **逃生舱**：MySQL / Oracle 要回读，通常用“写后按主键查”的两条语句，或用 `db.Ado` 裸 SQL 写方言原生语法；代价是两次往返，且“按主键查”在并发下可能被后续写覆盖，要在事务里做。

## ⑤ 验证与出处

- 片段 / 位置断言：`WaahDBL.Dialect.Tests/CrossDialect/05-OutputRenderingTests.cs:61-335`（`.Values` 链 SS / PG / LT 片段，MY / OR 否决）。
- 真方言整句：`WaahDBL.Dialect.Tests/CrossDialect/44-DefaultValueTests.cs:233-247`（`DefaultValues_带输出子句时语序正确`，SS / PG / LT，方言经 `ByName` 取得）。
- 整句 Golden：`WaahDBL.Core.Tests/OutputTests.cs:18-245`（TestDialect 的 Insert / Update / Delete，含匿名投影、整行通配、新旧对照，均为**渲染断言**）。
- `Stream()` 真库行为：`WaahDBL.RealDb.Tests/02-Insert/11-OutputStreamTests.cs:34-134`（五引擎，支持 OUTPUT/RETURNING 的方言实跑；`:59-80` 形状与 ToList 一致、`:97-128` 提前 break 不留读器）。
- 覆盖性质：SQL 为**渲染 / 片段 / 位置断言**（`.Values` 链无整句 Golden，真方言整句仅 `DefaultValues()` 入口那一条）；`.Stream()` 的执行语义由上述五引擎真库用例覆盖，不是只有渲染。`.StreamAsync()` 走 OUTPUT 链仍无用例。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V11-DML-Api-Design.md`；匿名类型投影的 V32 修复见 `OutputTests.cs:118-125` 注释。

上一篇：[18 Truncate](18-Truncate.md) · 下一篇：[20 批量写 Bulk](20-批量写Bulk.md)
