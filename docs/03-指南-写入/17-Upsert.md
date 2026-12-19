# 17 Upsert

> **一句话契约**：`Upsert<T>().Values(...)` 用键冲突判定“有则更新、无则插入”，三族语法按方言分化（SS/OR 走 `MERGE`，PG/SQLite 走 `ON CONFLICT`，MySQL 走 `ON DUPLICATE KEY`）。

## ① 一句话契约

同一条 Upsert 链，五家渲染成三种完全不同的语法。`DoNothing()` 与 `OnlyUpdateWhenChanged()` 在 MySQL 上语义会退化或被否决——这是本页最需要留意的地方，不是“换个写法就一样”。

## ② C# 例子

基本 Upsert（取自 `34-UpsertRenderingTests.cs`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.Upsert<UpsertProbe>()
        .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
        .ToRendered().Sql;
}
```

冲突即跳过：

```csharp
string sql = db.Upsert<UpsertProbe>()
    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
    .DoNothing()
    .ToRendered().Sql;
```

仅值变化时更新（MySQL 默认否决，见风险段）：

```csharp
string sql = db.Upsert<UpsertProbe>()
    .Values(new UpsertProbe { LotNo = "A", Seq = 1, Qty = 5m, Remark = "r" })
    .OnlyUpdateWhenChanged()
    .ToRendered().Sql;
```

表位覆盖（离婚后仍可指定表名，证据库有 `db.Table("tb_UpsertProbe_202601")` 用例）：

```csharp
string sql = db.Upsert<UpsertProbe>(db.Table("tb_UpsertProbe_202601"))
    .Values(new UpsertProbe { LotNo = "A", Seq = 1 })
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

基本形态，`db.Upsert<UpsertProbe>().Values(new UpsertProbe{ LotNo="A", Seq=1, Qty=5m, Remark="r" })`（五方言整句，逐字）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target] USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark]) ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq] WHEN MATCHED THEN UPDATE SET [qty] = [source].[qty], [remark] = [source].[remark] WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);` |
| PostgreSQL | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO UPDATE SET "qty" = EXCLUDED."qty", "remark" = EXCLUDED."remark"` |
| MySQL | ``INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`, `qty`, `remark`) VALUES (@p0, @p1, @p2, @p3) AS `new` ON DUPLICATE KEY UPDATE `qty` = `new`.`qty`, `remark` = `new`.`remark` `` |
| Oracle | `MERGE INTO "dbo"."tb_UpsertProbe" "target" USING (SELECT :p0 AS "lot_no", :p1 AS "Seq", :p2 AS "qty", :p3 AS "remark" FROM dual) "source" ON ("target"."lot_no" = "source"."lot_no" AND "target"."Seq" = "source"."Seq") WHEN MATCHED THEN UPDATE SET "qty" = "source"."qty", "remark" = "source"."remark" WHEN NOT MATCHED THEN INSERT ("lot_no", "Seq", "qty", "remark") VALUES ("source"."lot_no", "source"."Seq", "source"."qty", "source"."remark")` |
| SQLite | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO UPDATE SET "qty" = EXCLUDED."qty", "remark" = EXCLUDED."remark"` |

`DoNothing()`（SS / PG / LT 有整句，OR / MY 仅片段断言，**无整句 Golden**）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `MERGE INTO [dbo].[tb_UpsertProbe] WITH (HOLDLOCK) AS [target] USING (VALUES (@p0, @p1, @p2, @p3)) AS [source] ([lot_no], [Seq], [qty], [remark]) ON [target].[lot_no] = [source].[lot_no] AND [target].[Seq] = [source].[Seq] WHEN NOT MATCHED THEN INSERT ([lot_no], [Seq], [qty], [remark]) VALUES ([source].[lot_no], [source].[Seq], [source].[qty], [source].[remark]);` |
| PostgreSQL | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO NOTHING` |
| MySQL | 仅片段断言：`ON DUPLICATE KEY UPDATE \`lot_no\` = \`dbo\`.\`tb_UpsertProbe\`.\`lot_no\``（冲突键自赋值），**无整句 Golden** |
| Oracle | 仅片段断言：`MERGE … WHEN NOT MATCHED THEN INSERT (...) VALUES (...)`（省略 `WHEN MATCHED`），**无整句 Golden** |
| SQLite | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq", "qty", "remark") VALUES (@p0, @p1, @p2, @p3) ON CONFLICT ("lot_no", "Seq") DO NOTHING` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

`OnlyUpdateWhenChanged()`（证据库仅给 PG / LT 的 `WHERE` 片段，SS / OR 有整句 Golden 但未逐字收录于证据库，MY 否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | 有整句 Golden（`34` 号 :87-94），本证据库未逐字收录，待补整句 |
| PostgreSQL | 仅片段：`ON CONFLICT (...) DO UPDATE SET ... WHERE ((EXCLUDED."qty") IS DISTINCT FROM "dbo"."tb_UpsertProbe"."qty" OR (EXCLUDED."remark") IS DISTINCT FROM "dbo"."tb_UpsertProbe"."remark")` |
| MySQL | 构建期抛 `NotSupportedException`；Fallback 策略下降级并标记 `WasFallback`，无整句 Golden |
| Oracle | 有整句 Golden（`34` 号 :186-193），本证据库未逐字收录，待补整句 |
| SQLite | 仅片段：`ON CONFLICT (...) DO UPDATE SET ... WHERE ((EXCLUDED."qty") IS NOT "qty" OR (EXCLUDED."remark") IS NOT "remark")` |

**差异点评**：SS 的 `MERGE` 带 `WITH (HOLDLOCK)` 且整句以 `;` 结尾；Oracle 的 `MERGE` 用 `SELECT … FROM dual` 造 source，无分号；PG / SQLite 的 `ON CONFLICT` 用 `EXCLUDED.*`；MySQL 用 `AS new` 别名。三族语法不是同一句话的翻译，而是三种不同的数据库原语，跨库时别指望 SQL 文本相似。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：MySQL 没有 `DO NOTHING`，`DoNothing()` 退化为**冲突键自赋值**（`ON DUPLICATE KEY UPDATE lot_no = tb_UpsertProbe.lot_no`，设计取舍，项目记忆）。SQL 能跑、行数看着正常，但它是一次"更新"——`UPDATE` 触发器、审计列、`ON UPDATE` 时间戳可能被无意义触发；要真正“冲突就跳过”，不能依赖 MySQL 的 `DoNothing()`。
- **静默错风险**：MySQL 也没有 `IS DISTINCT FROM`，`OnlyUpdateWhenChanged()` 默认构建期否决；证据库里存在 Fallback 策略，能跑但会标记 `WasFallback`——这是**语义降级**，接不接要显式决定，别把降级结果当原语义用。
- **构建期否决**：`OnlyUpdateWhenChanged()` 在 MySQL 默认否决；旧值投影（`OUTPUT`/`RETURNING` 的 `deleted` 侧）在 MySQL / Oracle 否决、PG / SQLite 也否决（`37` 号）；冲突键不在插入列、显式列含自增列都否决（`63` 号）。
- **方言差异**：Oracle `MERGE` 的 source 用 `FROM dual`，Oracle 参数 `:pN`；SS 的 `HOLDLOCK` 用于并发安全，不要手删。
- **UseTempDB 通道（设计取舍，项目记忆）**：四家都实现了走临时表的通道，但 MySQL / Oracle 的临时表 DDL 会**隐式提交**，可能打断外层事务边界；用它之前先确认事务语义能接受，证据库对该通道无整句 Golden，本页不给 SQL。
- **规模**：`35-UpsertBatchLimitTests.cs:90-109` 断言 `Assert.Equal(522, rows)` 与 `expectedRows * 8` 个参数，批量 Upsert 受参数上限约束，注意分批。

## ⑤ 验证与出处

- 基本形态整句：`WaahDBL.Dialect.Tests/CrossDialect/34-UpsertRenderingTests.cs:37-43,162-169,211-214,253-256,298-301`（五方言）。
- `DoNothing()`：同文件 `:572-679`（SS / PG / OR / MY 整句；OR `:632-647`、MY `:661-679`），LT `:613-620` 仅片段。
- `OnlyUpdateWhenChanged()`：同文件 `:87-94`（SS 整句）、`:186-193`（OR 整句）、`:218-237,305-324,419-433`（PG / LT 片段，MY 否决 + Fallback）。
- 分批 / 守卫：`WaahDBL.Dialect.Tests/CrossDialect/35-UpsertBatchLimitTests.cs:90-109`；OUTPUT 否决 `37-…:39-56,129-147`；Columns 守卫 `63-…:28-83`。均 ⚠ 无整句 Golden。
- 覆盖性质：以上均为**渲染 / 片段 / 守卫断言，未跨库实跑**。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V92-Upsert-From-Design.md`；`D136`（`DoNothing`）、`D252`（`OnlyUpdateWhenChanged` 算式形态）见证据库注释。MySQL 退化与 UseTempDB 隐式提交为设计取舍（项目记忆）。

上一篇：[16 Update 与 Delete](16-Update与Delete.md) · 下一篇：[18 Truncate](18-Truncate.md)
